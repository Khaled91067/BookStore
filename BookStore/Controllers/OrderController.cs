using BookStore.Data;
using BookStore.Extensions;
using BookStore.Models;
using BookStore.Services.Implementation;
using BookStore.Services.Interfaces;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BookStore.Controllers
{
    public class OrderController : Controller
    {
        private readonly IPaymobService _paymobService;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly OrderService _orderService;
        private readonly ILogger<OrderController> _logger;

        public OrderController(
            UserManager<ApplicationUser> userManager,
            OrderService orderService,
            IPaymobService paymobService,
            ILogger<OrderController> logger)
        {
            _userManager = userManager;
            _orderService = orderService;
            _paymobService = paymobService;
            _logger = logger;
        }

        [HttpPost]
        [Authorize]
        [EnableRateLimiting("StrictPolicy")]
        public async Task<IActionResult> AddToCart(int bookId, int quantity = 1)
        {
            var cart = HttpContext.Session.Get<List<OrderItemVM>>("Cart") ?? new List<OrderItemVM>();

            if (!await _orderService.AddToCart(bookId, cart, quantity))
            {
                _logger.LogWarning("AddToCart failed for book {BookId} (user {UserId})", bookId, _userManager.GetUserId(User));
                if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
                {
                    return Json(new { success = false, message = "Could not add item to cart. Out of stock or invalid book." });
                }
                TempData["Error"] = "Could not add item to cart. Out of stock or invalid book.";
                return RedirectToAction("Index", "UserBook");
            }

            HttpContext.Session.Set("Cart", cart);

            var totalCount = cart.Sum(x => x.Quantity);
            TempData["Success"] = "Book added to cart successfully.";

            if (Request.Headers["X-Requested-With"] == "XMLHttpRequest")
            {
                return Json(new { success = true, message = "Book added to cart successfully.", cartCount = totalCount });
            }

            var referer = Request.Headers["Referer"].ToString();
            if (!string.IsNullOrEmpty(referer) && Url.IsLocalUrl(referer))
            {
                return Redirect(referer);
            }

            return RedirectToAction("Index", "UserBook");
        }

        public IActionResult Cart()
        {
            var cart = HttpContext.Session.Get<List<OrderItemVM>>("Cart") ?? new List<OrderItemVM>();

            var idempotencyKey = HttpContext.Session.Get<Guid?>("CheckoutIdempotencyKey");
            if (!idempotencyKey.HasValue || idempotencyKey.Value == Guid.Empty)
            {
                idempotencyKey = Guid.NewGuid();
                HttpContext.Session.Set("CheckoutIdempotencyKey", idempotencyKey.Value);
            }

            ViewBag.IdempotencyKey = idempotencyKey.Value;
            return View(cart);
        }

        [HttpPost]
        [Authorize]
        public IActionResult RemoveFromCart(int bookId)
        {
            var cart = HttpContext.Session.Get<List<OrderItemVM>>("Cart") ?? new List<OrderItemVM>();

            if (!_orderService.RemoveFromCart(bookId, cart))
            {
                _logger.LogWarning("RemoveFromCart failed for book {BookId} (user {UserId})", bookId, _userManager.GetUserId(User));
                TempData["Error"] = "Could not remove item from cart.";
                return RedirectToAction("Cart");
            }

            HttpContext.Session.Set("Cart", cart);
            TempData["Success"] = "Item removed from cart.";
            return RedirectToAction("Cart");
        }

        [Authorize]
        [HttpPost]
        [EnableRateLimiting("StrictPolicy")]
        public async Task<IActionResult> PlaceOrder(Guid? idempotencyKey)
        {
            var userId = _userManager.GetUserId(User);
            if (string.IsNullOrEmpty(userId))
            {
                return Unauthorized();
            }

            var sessionKey = HttpContext.Session.Get<Guid?>("CheckoutIdempotencyKey");

            // Server-side source of truth:
            // Use submitted key if provided and valid, otherwise fallback to session-associated key
            Guid key = (idempotencyKey.HasValue && idempotencyKey.Value != Guid.Empty)
                ? idempotencyKey.Value
                : (sessionKey.HasValue && sessionKey.Value != Guid.Empty ? sessionKey.Value : Guid.Empty);

            if (key == Guid.Empty)
            {
                _logger.LogWarning("PlaceOrder rejected: missing or invalid idempotency key for user {UserId}", userId);
                TempData["Error"] = "Invalid checkout session. Please try again.";
                return RedirectToAction("Cart");
            }

            // Security invariant: do not trust arbitrary client GUIDs.
            // If the key does not match the server session key, it is only accepted if it resolves to an existing order for this user (retry / double-click after session cleared).
            if (sessionKey.HasValue && sessionKey.Value != Guid.Empty && key != sessionKey.Value)
            {
                var existingOrderId = await _orderService.GetExistingOrderIdAsync(userId, key);
                if (!existingOrderId.HasValue)
                {
                    _logger.LogWarning("PlaceOrder rejected: untrusted idempotency key {Key} for user {UserId}", key, userId);
                    TempData["Error"] = "Invalid checkout attempt. Please try again.";
                    return RedirectToAction("Cart");
                }
            }

            var cart = HttpContext.Session.Get<List<OrderItemVM>>("Cart");

            int? orderId = await _orderService.PlaceOrder(userId, cart, key);

            if (!orderId.HasValue)
            {
                _logger.LogWarning("PlaceOrder failed for user {UserId}", userId);
                TempData["Error"] = "Could not place the order. Please try again.";
                return RedirectToAction("Cart");
            }

            HttpContext.Session.Remove("Cart");
            HttpContext.Session.Remove("CheckoutIdempotencyKey");
            return RedirectToAction("Checkout", new { id = orderId.Value });
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> ViewOrders(string? searchTerm)
        {
            var user = await _userManager.GetUserAsync(User);

            if (user == null)
                return Unauthorized();

            var orders = await _orderService.GetUserOrdersAsync(user.Id, searchTerm);

            return View(orders);
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Checkout(int id)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Unauthorized();

            if (!await _orderService.OrderBelongsToUserAsync(id, user.Id))
            {
                _logger.LogWarning("Checkout GET: order {OrderId} not found or does not belong to user {UserId}", id, user.Id);
                return NotFound();
            }

            if (await _orderService.IsOrderPaidAsync(id))
            {
                _logger.LogInformation("Checkout: order {OrderId} already paid — redirecting user {UserId}", id, user.Id);
                TempData["Success"] = "This order has already been paid successfully.";
                return RedirectToAction("ViewOrders");
            }

            var vm = await _orderService.PrepareCheckOutVMAsync(id, user);

            if (vm == null)
            {
                _logger.LogWarning("Checkout GET: order {OrderId} not found for user {UserId}", id, user.Id);
                return NotFound();
            }

            return View(vm);
        }

        [HttpPost]
        [Authorize]
        [EnableRateLimiting("StrictPolicy")]
        public async Task<IActionResult> Checkout(CheckOutVM vm, int orderId)
        {
            var user = await _userManager.GetUserAsync(User);
            if (user == null)
                return Unauthorized();

            if (!await _orderService.OrderBelongsToUserAsync(orderId, user.Id))
            {
                _logger.LogWarning("Checkout POST: order {OrderId} not found or does not belong to user {UserId}", orderId, user.Id);
                return NotFound();
            }

            if (await _orderService.IsOrderPaidAsync(orderId))
            {
                _logger.LogInformation("Checkout POST: order {OrderId} already paid — redirecting user {UserId}", orderId, user.Id);
                TempData["Success"] = "This order has already been paid successfully.";
                return RedirectToAction("ViewOrders");
            }

            if (!ModelState.IsValid)
            {
                _logger.LogWarning("Checkout POST: invalid model for order {OrderId}, user {UserId}", orderId, user.Id);
                if (!await _orderService.ReloadCheckoutOrderItemsAsync(vm, orderId, user.Id))
                {
                    _logger.LogWarning("Checkout POST: failed to reload order items for order {OrderId}, user {UserId}", orderId, user.Id);
                    return NotFound();
                }
                return View(vm);
            }

            await _orderService.UpdateUserAddressAsync(user, vm);

            var updated = await _orderService.UpdatePaymentMethodAsync(orderId, user.Id, vm.PaymentMethod);
            if (!updated)
            {
                _logger.LogWarning("Checkout POST: failed to update payment method for order {OrderId}, user {UserId}", orderId, user.Id);
                return NotFound();
            }

            if (vm.PaymentMethod == PaymentMethod.Cash)
            {
                return RedirectToAction("PaymentResult", "Payment", new { orderId = orderId });
            }
            else
            {
                var checkoutUrl = await _paymobService.CreateIntentionAsync(orderId, user.Id);
                return Redirect(checkoutUrl);
            }
        }
    }
}
