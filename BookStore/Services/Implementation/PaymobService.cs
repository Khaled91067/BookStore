using BookStore.Data;
using BookStore.DTOs.Paymob;
using BookStore.Helpers;
using BookStore.Models;
using BookStore.Services.Interfaces;
using BookStore.ViewModels;
using Microsoft.EntityFrameworkCore;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace BookStore.Services.Implementation
{
    public class PaymobService : IPaymobService
    {
        private static readonly ConcurrentDictionary<int, SemaphoreSlim> _orderLocks = new();
        private readonly HttpClient _httpClient;
        private readonly IConfiguration _configuration;
        private readonly ApplicationDbContext _context;
        private readonly ILogger<PaymobService> _logger;

        public PaymobService(HttpClient httpClient, IConfiguration configuration, ApplicationDbContext context, ILogger<PaymobService> logger)
        {
            _httpClient = httpClient;
            _configuration = configuration;
            _context = context;
            _logger = logger;
        }

        public async Task<OrderVM?> GetPaymentResultAsync(int orderId, string userId)
        {
            var payment = await _context.Payments
                .Where(p => p.OrderId == orderId && p.Order.UserId == userId)
                .OrderByDescending(p => p.PaymentId)
                .FirstOrDefaultAsync();

            if (payment == null)
            {
                _logger.LogWarning("GetPaymentResult: no payment found for order {OrderId} belonging to user {UserId}", orderId, userId);
                return null;
            }

            var vm = new OrderVM
            {
                OrderId = orderId,
                PaymentStatus = payment.PaymentStatus,
                PaymentMethod = payment.PaymentMethod,
                TransactionId = payment.TransactionId ?? string.Empty
            };
            return vm;
        }

        public async Task<string> CreateIntentionAsync(int orderId, string userId)
        {
            _logger.LogInformation("Creating Paymob payment intention for order {OrderId} by user {UserId}", orderId, userId);

            if (orderId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                _logger.LogWarning("CreateIntention failed: invalid orderId ({OrderId}) or userId ({UserId})", orderId, userId);
                throw new InvalidOperationException("Order not found or unauthorized.");
            }

            var semaphore = _orderLocks.GetOrAdd(orderId, _ => new SemaphoreSlim(1, 1));
            await semaphore.WaitAsync();

            try
            {
                var order = await _context.Orders
                    .Include(o => o.User)
                    .Include(o => o.OrderItems)
                        .ThenInclude(i => i.Book)
                    .Include(o => o.Payments)
                    .FirstOrDefaultAsync(o => o.OrderId == orderId && o.UserId == userId);

                if (order == null)
                {
                    _logger.LogWarning("CreateIntention failed: order {OrderId} not found or does not belong to user {UserId}", orderId, userId);
                    throw new InvalidOperationException("Order not found or unauthorized.");
                }

                if (order.Payments == null || !order.Payments.Any())
                {
                    _logger.LogWarning("CreateIntention failed: payment record for order {OrderId} is missing", orderId);
                    throw new InvalidOperationException("Payment is already completed or invalid.");
                }

                if (order.Payments.Any(p => p.PaymentStatus == PaymentStatus.Succeeded))
                {
                    _logger.LogWarning("CreateIntention failed: order {OrderId} already has a succeeded payment", orderId);
                    throw new InvalidOperationException("Payment is already completed or invalid.");
                }

                var totalPrice = order.OrderItems.Sum(i => i.Price * i.Quantity);
                if (totalPrice <= 0)
                {
                    _logger.LogWarning("CreateIntention failed: order {OrderId} has invalid total price {TotalPrice}", orderId, totalPrice);
                    throw new InvalidOperationException("Order total is invalid.");
                }

                var latestPayment = order.Payments
                    .OrderByDescending(p => p.PaymentId)
                    .FirstOrDefault();

                var publicKey = _configuration["Paymob:PublicKey"];

                // Check for existing active pending intention that can be safely reused
                if (latestPayment != null &&
                    latestPayment.PaymentStatus == PaymentStatus.Pending &&
                    !string.IsNullOrWhiteSpace(latestPayment.ProviderReference))
                {
                    var parts = latestPayment.ProviderReference.Split(':');
                    if (parts.Length == 2 &&
                        long.TryParse(parts[0], out var existingOrderId) &&
                        !string.IsNullOrWhiteSpace(parts[1]) &&
                        latestPayment.Amount == totalPrice &&
                        (DateTime.UtcNow - latestPayment.CreatedAt) < TimeSpan.FromHours(24))
                    {
                        var existingClientSecret = parts[1];
                        var existingCheckoutUrl = $"https://accept.paymob.com/unifiedcheckout/?publicKey={publicKey}&clientSecret={existingClientSecret}";

                        _logger.LogInformation("Reusing existing active Paymob intention for order {OrderId}, provider reference {ProviderReference}",
                            orderId, LogMask.TransactionId(existingOrderId.ToString()));

                        return existingCheckoutUrl;
                    }
                }

                // Determine active payment record: create new payment for retries if latest failed
                Payment activePayment;
                if (latestPayment == null || latestPayment.PaymentStatus == PaymentStatus.Failed)
                {
                    activePayment = new Payment
                    {
                        OrderId = order.OrderId,
                        Amount = totalPrice,
                        PaymentStatus = PaymentStatus.Pending,
                        PaymentMethod = PaymentMethod.Paymob,
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.Payments.Add(activePayment);
                    _logger.LogInformation("Created new payment record for retry on order {OrderId}", orderId);
                }
                else
                {
                    activePayment = latestPayment;
                    activePayment.PaymentMethod = PaymentMethod.Paymob;
                    activePayment.Amount = totalPrice;
                }

                var request = new HttpRequestMessage(HttpMethod.Post, "https://accept.paymob.com/v1/intention/");
                var secretKey = _configuration["Paymob:SecretKey"];

                request.Headers.Add("Authorization", $"Token {secretKey}");

                var configuredBaseUrl = _configuration["Paymob:BaseUrl"];
                if (string.IsNullOrWhiteSpace(configuredBaseUrl))
                {
                    _logger.LogError("Paymob:BaseUrl configuration is missing or empty");
                    throw new InvalidOperationException("Paymob:BaseUrl configuration is missing or empty.");
                }

                var baseUrl = configuredBaseUrl.TrimEnd('/');

                var body = new CreateIntentionRequestDto
                {
                    Amount = (int)(totalPrice * 100),
                    Currency = "EGP",
                    PaymentMethods = new[] { _configuration.GetValue<int?>("Paymob:IntegrationId") ?? 5733305 },
                    Items = order.OrderItems.Select(i => new PaymobItemDto
                    {
                        Name = i.Book?.Title ?? string.Empty,
                        Amount = (int)Math.Round(i.Price * 100m, MidpointRounding.AwayFromZero),
                        Description = i.Book?.Description ?? string.Empty,
                        Quantity = i.Quantity
                    }).ToList(),
                    BillingData = new BillingDataDto
                    {
                        FirstName = order.User?.FirstName ?? string.Empty,
                        LastName = order.User?.LastName ?? string.Empty,
                        Email = order.User?.Email ?? string.Empty,       // not logged — masked elsewhere
                        PhoneNumber = order.User?.PhoneNumber ?? string.Empty,
                        Address = string.IsNullOrWhiteSpace(order.User?.Address) ? "NA" : order.User.Address
                    },
                    SpecialReference = order.OrderId.ToString(),
                    NotificationUrl = $"{baseUrl}/Payment/Webhook",
                    RedirectionUrl = $"{baseUrl}/Payment/PaymentResult?orderId={order.OrderId}"
                };

                var json = JsonSerializer.Serialize(body);
                var content = new StringContent(json, Encoding.UTF8, "application/json");
                request.Content = content;

                var response = await _httpClient.SendAsync(request);

                if (!response.IsSuccessStatusCode)
                {
                    _logger.LogError("Paymob API call failed for order {OrderId}: HTTP {StatusCode}", orderId, (int)response.StatusCode);
                    response.EnsureSuccessStatusCode(); // rethrows
                }

                var result = await response.Content.ReadAsStringAsync();
                var intentionResponse = JsonSerializer.Deserialize<CreateIntentionResponseDto>(result);

                var clientSecret = intentionResponse?.ClientSecret ?? string.Empty;
                var paymobOrderId = intentionResponse?.IntentionOrderId ?? 0;

                if (paymobOrderId <= 0 || string.IsNullOrWhiteSpace(clientSecret))
                {
                    _logger.LogError("Paymob API returned invalid response for order {OrderId}: paymobOrderId={PaymobOrderId}", orderId, paymobOrderId);
                    throw new InvalidOperationException("Invalid response from payment gateway.");
                }

                var checkoutUrl = $"https://accept.paymob.com/unifiedcheckout/?publicKey={publicKey}&clientSecret={clientSecret}";

                activePayment.ProviderReference = $"{paymobOrderId}:{clientSecret}";
                await _context.SaveChangesAsync();

                _logger.LogInformation("Paymob intention created for order {OrderId}, provider reference {ProviderReference}",
                    orderId, LogMask.TransactionId(paymobOrderId.ToString()));

                return checkoutUrl;
            }
            finally
            {
                semaphore.Release();
                if (semaphore.CurrentCount == 1)
                {
                    _orderLocks.TryRemove(new KeyValuePair<int, SemaphoreSlim>(orderId, semaphore));
                }
            }
        }

        public async Task ProcessWebhookAsync(PaymobWebHookDto webhook)
        {
            if (webhook?.Obj == null)
            {
                _logger.LogWarning("ProcessWebhook failed: payload or transaction object is null");
                return;
            }

            await ProcessTransactionAsync(webhook.Obj, "Real Paymob webhook", null, null);
        }

        /// <summary>
        /// DEVELOPMENT ONLY. The caller (PaymentController.PaymentResult) must have verified the
        /// environment and the redirect HMAC. Applies the same rules as the webhook, additionally
        /// scoped to the given local order and user.
        /// </summary>
        public async Task ProcessDevelopmentRedirectAsync(PaymobTransactionDto transaction, int orderId, string userId)
        {
            if (transaction == null || orderId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                _logger.LogWarning("Development redirect processing rejected: missing transaction, order or user");
                return;
            }

            await ProcessTransactionAsync(transaction, "Development redirect", orderId, userId);
        }

        private async Task ProcessTransactionAsync(PaymobTransactionDto txn, string source, int? expectedOrderId, string? expectedUserId)
        {
            var success = txn.Success;
            var isPending = txn.Pending;
            var paymobOrderId = txn.Order?.Id ?? 0;
            var transactionId = txn.Id;
            var currency = txn.Currency;

            // 1. Transaction ID & Order ID validation
            if (transactionId <= 0 || paymobOrderId <= 0)
            {
                _logger.LogWarning("{Source}: validation failed: invalid transaction ID ({TransactionId}) or Paymob order ID ({PaymobOrderId})",
                    source, transactionId, paymobOrderId);
                return;
            }

            _logger.LogInformation("{Source}: received paymobOrderId {PaymobOrderId}, transactionId {TransactionId}, success={Success}, pending={Pending}",
                source, LogMask.TransactionId(paymobOrderId.ToString()), LogMask.TransactionId(transactionId.ToString()), success, isPending);

            // 2. Correct mapping to local payment record
            var paymobOrderStr = paymobOrderId.ToString();
            var paymentQuery = _context.Payments
                .Where(p => p.ProviderReference == paymobOrderStr
                         || (p.ProviderReference != null && p.ProviderReference.StartsWith(paymobOrderStr + ":")));

            // Development redirect only: the payment must also belong to the local order and user from the redirect
            if (expectedOrderId.HasValue)
                paymentQuery = paymentQuery.Where(p => p.OrderId == expectedOrderId.Value);
            if (expectedUserId != null)
                paymentQuery = paymentQuery.Where(p => p.Order.UserId == expectedUserId);

            var payment = await paymentQuery.FirstOrDefaultAsync();

            if (payment == null)
            {
                _logger.LogWarning("{Source}: no matching payment found for provider reference {ProviderReference}",
                    source, LogMask.TransactionId(paymobOrderId.ToString()));
                return;
            }

            _logger.LogInformation("{Source}: payment {PaymentId} for order {OrderId} resolved", source, payment.PaymentId, payment.OrderId);

            // 3. Idempotent processing: if already Succeeded, ignore duplicate webhook
            if (payment.PaymentStatus == PaymentStatus.Succeeded)
            {
                _logger.LogInformation("{Source}: payment for order {OrderId} is already Succeeded. Skipping duplicate processing.", source, payment.OrderId);
                return;
            }

            // 4. Amount verification (in cents)
            var expectedCents = (long)Math.Round(payment.Amount * 100);
            if (txn.AmountCents != expectedCents)
            {
                _logger.LogWarning("{Source}: amount mismatch for order {OrderId}: expected {Expected} cents, received {Received} cents",
                    source, payment.OrderId, expectedCents, txn.AmountCents);
                return;
            }

            // 5. Currency verification (BookStore prices are in EGP)
            if (!string.IsNullOrEmpty(currency) && !string.Equals(currency, "EGP", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogWarning("{Source}: currency mismatch for order {OrderId}: expected EGP, received {Currency}",
                    source, payment.OrderId, currency);
                return;
            }

            _logger.LogInformation("{Source}: amount and currency validated for order {OrderId}", source, payment.OrderId);

            // 6. Transaction status validation
            var previousStatus = payment.PaymentStatus;
            if (success && !isPending && !txn.ErrorOccured)
            {
                payment.PaymentStatus = PaymentStatus.Succeeded;
                payment.TransactionId = transactionId.ToString();
                payment.PaymentMethod = PaymentMethod.Paymob;

                _logger.LogInformation("{Source}: payment SUCCEEDED for order {OrderId}, transaction {TransactionId} ({Previous} -> Succeeded)",
                    source, payment.OrderId, LogMask.TransactionId(transactionId.ToString()), previousStatus);
            }
            else if (!isPending)
            {
                payment.PaymentStatus = PaymentStatus.Failed;
                payment.TransactionId = transactionId.ToString();
                _logger.LogWarning("{Source}: payment FAILED for order {OrderId}, transaction {TransactionId} ({Previous} -> Failed)",
                    source, payment.OrderId, LogMask.TransactionId(transactionId.ToString()), previousStatus);
            }
            else
            {
                _logger.LogInformation("{Source}: payment PENDING for order {OrderId}, transaction {TransactionId}",
                    source, payment.OrderId, LogMask.TransactionId(transactionId.ToString()));
                return;
            }

            await _context.SaveChangesAsync();
        }
    }
}
