using BookStore.Data;
using BookStore.DTOs.Paymob;
using BookStore.Models;
using BookStore.Services.Implementation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text;
using System.Text.Json;
using Xunit;

namespace BookStore.Tests.Services;

public class PaymobServiceTests : IDisposable
{
    private readonly ApplicationDbContext _context;
    private readonly PaymobService _service;

    public PaymobServiceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options;

        _context = new ApplicationDbContext(options);

        var configMock = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "Paymob:SecretKey", "test-secret" },
                { "Paymob:PublicKey", "test-public" },
                { "Paymob:BaseUrl", "https://localhost:7065" }
            })
            .Build();

        var httpClient = new HttpClient();

        _service = new PaymobService(
            httpClient,
            configMock,
            _context,
            NullLogger<PaymobService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    [Fact]
    public async Task CreateIntentionAsync_OrderNotFound_ThrowsInvalidOperationException()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.CreateIntentionAsync(9999, "user-1"));
    }

    [Fact]
    public async Task CreateIntentionAsync_UserDoesNotOwnOrder_ThrowsInvalidOperationException()
    {
        // Arrange
        var order = new Order { UserId = "victim-user", OrderDate = DateTime.UtcNow, TotalAmount = 100m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 100m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act & Assert: Attacker attempts to create intention for victim's order
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.CreateIntentionAsync(order.OrderId, "attacker-user"));
    }

    [Fact]
    public async Task CreateIntentionAsync_OrderAlreadyPaid_ThrowsInvalidOperationException()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 100m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 100m,
            PaymentStatus = PaymentStatus.Succeeded, // Already paid!
            PaymentMethod = PaymentMethod.Paymob
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.CreateIntentionAsync(order.OrderId, "user-1"));
    }

    [Fact]
    public async Task CreateIntentionAsync_NoPaymentRecord_ThrowsInvalidOperationException()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 100m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        // Act & Assert: Order has no payments
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _service.CreateIntentionAsync(order.OrderId, "user-1"));
    }

    // ──────────────────────────────────────────────────────────────────
    // GetPaymentResultAsync
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task GetPaymentResultAsync_UserOwnsOrder_ReturnsOrderVM()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Succeeded,
            PaymentMethod = PaymentMethod.Paymob,
            TransactionId = "txn-12345"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.GetPaymentResultAsync(order.OrderId, "user-1");

        // Assert
        Assert.NotNull(result);
        Assert.Equal(order.OrderId, result.OrderId);
        Assert.Equal(PaymentStatus.Succeeded, result.PaymentStatus);
        Assert.Equal("txn-12345", result.TransactionId);
    }

    [Fact]
    public async Task GetPaymentResultAsync_UserDoesNotOwnOrder_ReturnsNull()
    {
        // Arrange
        var order = new Order { UserId = "victim-user", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Succeeded,
            PaymentMethod = PaymentMethod.Paymob,
            TransactionId = "txn-12345"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act: Attacker queries victim's payment result
        var result = await _service.GetPaymentResultAsync(order.OrderId, "attacker-user");

        // Assert
        Assert.Null(result);
    }

    [Fact]
    public async Task GetPaymentResultAsync_OrderNotFound_ReturnsNull()
    {
        // Act
        var result = await _service.GetPaymentResultAsync(9999, "user-1");

        // Assert
        Assert.Null(result);
    }

    // ──────────────────────────────────────────────────────────────────
    // ProcessWebhookAsync
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ProcessWebhookAsync_ValidWebhook_UpdatesPaymentStatusToSucceeded()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob,
            ProviderReference = "123"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        var webhookDto = new BookStore.DTOs.Paymob.PaymobWebHookDto
        {
            Obj = new BookStore.DTOs.Paymob.PaymobTransactionDto
            {
                Id = 998877,
                AmountCents = 5000,
                Currency = "EGP",
                Success = true,
                Pending = false,
                Order = new BookStore.DTOs.Paymob.PaymobOrderDto { Id = 123 }
            }
        };

        // Act
        await _service.ProcessWebhookAsync(webhookDto);

        // Assert
        var updated = await _context.Payments.FirstOrDefaultAsync(p => p.PaymentId == payment.PaymentId);
        Assert.NotNull(updated);
        Assert.Equal(PaymentStatus.Succeeded, updated.PaymentStatus);
        Assert.Equal("998877", updated.TransactionId);
    }

    [Fact]
    public async Task ProcessWebhookAsync_AmountMismatch_DoesNotUpdatePayment()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob,
            ProviderReference = "456"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        var webhookDto = new BookStore.DTOs.Paymob.PaymobWebHookDto
        {
            Obj = new BookStore.DTOs.Paymob.PaymobTransactionDto
            {
                Id = 998877,
                AmountCents = 1000, // 10 EGP instead of 50 EGP!
                Currency = "EGP",
                Success = true,
                Pending = false,
                Order = new BookStore.DTOs.Paymob.PaymobOrderDto { Id = 456 }
            }
        };

        // Act
        await _service.ProcessWebhookAsync(webhookDto);

        // Assert
        var unchanged = await _context.Payments.FirstOrDefaultAsync(p => p.PaymentId == payment.PaymentId);
        Assert.NotNull(unchanged);
        Assert.Equal(PaymentStatus.Pending, unchanged.PaymentStatus); // Untouched
    }

    [Fact]
    public async Task ProcessWebhookAsync_CurrencyMismatch_DoesNotUpdatePayment()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob,
            ProviderReference = "789"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        var webhookDto = new BookStore.DTOs.Paymob.PaymobWebHookDto
        {
            Obj = new BookStore.DTOs.Paymob.PaymobTransactionDto
            {
                Id = 998877,
                AmountCents = 5000,
                Currency = "USD", // Wrong currency!
                Success = true,
                Pending = false,
                Order = new BookStore.DTOs.Paymob.PaymobOrderDto { Id = 789 }
            }
        };

        // Act
        await _service.ProcessWebhookAsync(webhookDto);

        // Assert
        var unchanged = await _context.Payments.FirstOrDefaultAsync(p => p.PaymentId == payment.PaymentId);
        Assert.NotNull(unchanged);
        Assert.Equal(PaymentStatus.Pending, unchanged.PaymentStatus);
    }

    [Fact]
    public async Task ProcessWebhookAsync_DuplicateWebhook_IsIdempotent()
    {
        // Arrange: Payment is already Succeeded
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = PaymentStatus.Succeeded, // Already paid
            PaymentMethod = PaymentMethod.Paymob,
            TransactionId = "original-txn",
            ProviderReference = "101"
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        var webhookDto = new BookStore.DTOs.Paymob.PaymobWebHookDto
        {
            Obj = new BookStore.DTOs.Paymob.PaymobTransactionDto
            {
                Id = 999999, // Duplicate with different transaction
                AmountCents = 5000,
                Currency = "EGP",
                Success = true,
                Pending = false,
                Order = new BookStore.DTOs.Paymob.PaymobOrderDto { Id = 101 }
            }
        };

        // Act
        await _service.ProcessWebhookAsync(webhookDto);

        // Assert: Original transaction ID is preserved
        var existing = await _context.Payments.FirstOrDefaultAsync(p => p.PaymentId == payment.PaymentId);
        Assert.NotNull(existing);
        Assert.Equal(PaymentStatus.Succeeded, existing.PaymentStatus);
        Assert.Equal("original-txn", existing.TransactionId);
    }

    // ──────────────────────────────────────────────────────────────────
    // ProcessDevelopmentRedirectAsync (Development-only fallback; shares core with webhook)
    // ──────────────────────────────────────────────────────────────────

    private async Task<(Order order, Payment payment)> SeedPendingPaymentAsync(
        string providerReference = "5555:secret", PaymentStatus status = PaymentStatus.Pending, string userId = "user-1")
    {
        var order = new Order { UserId = userId, OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 50m,
            PaymentStatus = status,
            PaymentMethod = PaymentMethod.Paymob,
            ProviderReference = providerReference,
            TransactionId = status == PaymentStatus.Succeeded ? "original-txn" : null
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();
        return (order, payment);
    }

    private static PaymobTransactionDto Txn(long paymobOrderId = 5555, bool success = true, bool pending = false,
        long amountCents = 5000, string currency = "EGP", long id = 424242) => new()
    {
        Id = id,
        AmountCents = amountCents,
        Currency = currency,
        Success = success,
        Pending = pending,
        Order = new PaymobOrderDto { Id = paymobOrderId }
    };

    private async Task<Payment> ReloadAsync(Payment p)
    {
        _context.ChangeTracker.Clear();
        return await _context.Payments.AsNoTracking().FirstAsync(x => x.PaymentId == p.PaymentId);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_SuccessfulTransaction_MarksPaymentSucceeded()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(), order.OrderId, "user-1");

        var updated = await ReloadAsync(payment);
        Assert.Equal(PaymentStatus.Succeeded, updated.PaymentStatus);
        Assert.Equal("424242", updated.TransactionId);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_PendingTransaction_RemainsPending()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(success: false, pending: true), order.OrderId, "user-1");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_FailedTransaction_DoesNotSucceed()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(success: false), order.OrderId, "user-1");

        Assert.NotEqual(PaymentStatus.Succeeded, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_WrongAmount_RemainsPending()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(amountCents: 100), order.OrderId, "user-1");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_WrongCurrency_RemainsPending()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(currency: "USD"), order.OrderId, "user-1");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_UnknownPaymobOrderId_DoesNotModifyPayment()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(paymobOrderId: 9999), order.OrderId, "user-1");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_AlreadySucceeded_IsNotProcessedAgain()
    {
        var (order, payment) = await SeedPendingPaymentAsync(status: PaymentStatus.Succeeded);

        await _service.ProcessDevelopmentRedirectAsync(Txn(id: 777777), order.OrderId, "user-1");

        var existing = await ReloadAsync(payment);
        Assert.Equal(PaymentStatus.Succeeded, existing.PaymentStatus);
        Assert.Equal("original-txn", existing.TransactionId);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_OtherUsersOrder_DoesNotModifyPayment()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(), order.OrderId, "attacker-user");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public async Task ProcessDevelopmentRedirectAsync_RedirectOrderIdDiffersFromPaymentOrder_DoesNotModifyPayment()
    {
        var (order, payment) = await SeedPendingPaymentAsync();

        await _service.ProcessDevelopmentRedirectAsync(Txn(), order.OrderId + 1000, "user-1");

        Assert.Equal(PaymentStatus.Pending, (await ReloadAsync(payment)).PaymentStatus);
    }

    [Fact]
    public void BillingDataDto_SerializesAllRequiredPaymobFields()
    {
        // Arrange
        var billingData = new BookStore.DTOs.Paymob.BillingDataDto
        {
            FirstName = "Ahmed",
            LastName = "Ali",
            Email = "test@example.com",
            PhoneNumber = "+201000000000",
            Address = "123 Main St"
        };

        // Act
        var json = System.Text.Json.JsonSerializer.Serialize(billingData);
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var root = doc.RootElement;

        // Assert: All required Paymob fields must be present
        Assert.True(root.TryGetProperty("apartment", out var apartment) && !string.IsNullOrWhiteSpace(apartment.GetString()));
        Assert.True(root.TryGetProperty("first_name", out var fn) && fn.GetString() == "Ahmed");
        Assert.True(root.TryGetProperty("last_name", out var ln) && ln.GetString() == "Ali");
        Assert.True(root.TryGetProperty("street", out var street) && street.GetString() == "123 Main St");
        Assert.True(root.TryGetProperty("building", out var building) && !string.IsNullOrWhiteSpace(building.GetString()));
        Assert.True(root.TryGetProperty("phone_number", out var phone) && phone.GetString() == "+201000000000");
        Assert.True(root.TryGetProperty("city", out var city) && !string.IsNullOrWhiteSpace(city.GetString()));
        Assert.True(root.TryGetProperty("country", out var country) && country.GetString() == "EG");
        Assert.True(root.TryGetProperty("email", out var email) && email.GetString() == "test@example.com");
        Assert.True(root.TryGetProperty("floor", out var floor) && !string.IsNullOrWhiteSpace(floor.GetString()));
        Assert.True(root.TryGetProperty("state", out var state) && !string.IsNullOrWhiteSpace(state.GetString()));
        Assert.True(root.TryGetProperty("postal_code", out var postal) && !string.IsNullOrWhiteSpace(postal.GetString()));
    }

    [Fact]
    public async Task CreateIntentionAsync_BuildsRequestPayload_WithCorrectItemsAndBillingData()
    {
        // Arrange
        var user = new ApplicationUser
        {
            Id = "real-user-1",
            UserName = "realuser@domain.com",
            FirstName = "Karim",
            LastName = "Mostafa",
            Email = "karim@domain.com",
            PhoneNumber = "+201234567890",
            Address = "45 Al-Galaa St"
        };
        _context.Users.Add(user);

        var bookWithDesc = new Book
        {
            BookId = 101,
            Title = "Clean Architecture",
            Description = "A Craftsman's Guide to Software Structure and Design",
            Price = 45.50m
        };
        var bookWithoutDesc = new Book
        {
            BookId = 102,
            Title = "Refactoring",
            Description = string.Empty,
            Price = 30.00m
        };
        _context.Books.AddRange(bookWithDesc, bookWithoutDesc);

        var order = new Order
        {
            OrderId = 501,
            UserId = user.Id,
            User = user,
            OrderDate = DateTime.UtcNow,
            TotalAmount = 121.00m
        };
        _context.Orders.Add(order);

        var orderItems = new List<OrderItem>
        {
            new OrderItem
            {
                OrderId = order.OrderId,
                BookId = bookWithDesc.BookId,
                Book = bookWithDesc,
                Quantity = 2,
                Price = 45.50m
            },
            new OrderItem
            {
                OrderId = order.OrderId,
                BookId = bookWithoutDesc.BookId,
                Book = bookWithoutDesc,
                Quantity = 1,
                Price = 30.00m
            }
        };
        _context.OrderItems.AddRange(orderItems);

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 121.00m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Paymob
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        var paymobResponseJson = "{\"client_secret\": \"test_cs_abc123\", \"intention_order_id\": 999111}";
        var handler = new CapturingHttpMessageHandler(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new StringContent(paymobResponseJson, Encoding.UTF8, "application/json")
        });

        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "Paymob:SecretKey", "test-secret" },
                { "Paymob:PublicKey", "test-public" },
                { "Paymob:BaseUrl", "https://localhost:7065" },
                { "Paymob:IntegrationId", "158" }
            })
            .Build();

        var customService = new PaymobService(
            new HttpClient(handler),
            config,
            _context,
            NullLogger<PaymobService>.Instance);

        // Act
        var checkoutUrl = await customService.CreateIntentionAsync(order.OrderId, user.Id);

        // Assert
        Assert.NotNull(checkoutUrl);
        Assert.Contains("publicKey=test-public", checkoutUrl);
        Assert.Contains("clientSecret=test_cs_abc123", checkoutUrl);

        Assert.NotNull(handler.CapturedContent);
        var requestDto = JsonSerializer.Deserialize<CreateIntentionRequestDto>(handler.CapturedContent);
        Assert.NotNull(requestDto);

        // 1. Paymob items are generated from actual OrderItems (count matches)
        Assert.Equal(2, requestDto.Items.Count);

        // 2, 3, 4. Item 1: quantity from OrderItem.Quantity, amount from OrderItem.Price in cents, name from Book.Title
        var item1 = requestDto.Items[0];
        Assert.Equal("Clean Architecture", item1.Name);
        Assert.Equal(4550, item1.Amount);
        Assert.Equal(2, item1.Quantity);
        // 5. Book description is included ONLY if Book model actually provides one
        Assert.Equal("A Craftsman's Guide to Software Structure and Design", item1.Description);

        // Item 2: without description - preserves empty without inventing placeholder
        var item2 = requestDto.Items[1];
        Assert.Equal("Refactoring", item2.Name);
        Assert.Equal(3000, item2.Amount);
        Assert.Equal(1, item2.Quantity);
        Assert.Equal(string.Empty, item2.Description);

        // 6. Real user billing information is preserved
        Assert.Equal("Karim", requestDto.BillingData.FirstName);
        Assert.Equal("Mostafa", requestDto.BillingData.LastName);
        Assert.Equal("karim@domain.com", requestDto.BillingData.Email);
        Assert.Equal("+201234567890", requestDto.BillingData.PhoneNumber);
        Assert.Equal("45 Al-Galaa St", requestDto.BillingData.Address);

        // 7. No fake email/phone/name values introduced
        Assert.NotEqual("test@test.com", requestDto.BillingData.Email);
        Assert.NotEqual("+201000000000", requestDto.BillingData.PhoneNumber);

        // 8. Existing amount/currency/payment method behavior remains unchanged
        var expectedTotalCents = (int)((45.50m * 2 + 30.00m * 1) * 100);
        Assert.Equal(expectedTotalCents, requestDto.Amount);
        Assert.Equal("EGP", requestDto.Currency);
        Assert.Equal(new[] { 158 }, requestDto.PaymentMethods);
        Assert.Equal(order.OrderId.ToString(), requestDto.SpecialReference);
    }

    [Fact]
    public void CreateIntentionRequestDto_SerializesReferencePaymobFields()
    {
        var dto = new CreateIntentionRequestDto
        {
            Amount = 2000,
            Currency = "EGP",
            PaymentMethods = new[] { 158 },
            Items = new List<PaymobItemDto>
            {
                new()
                {
                    Name = "Item name",
                    Amount = 2000,
                    Description = "Item description",
                    Quantity = 1
                }
            },
            BillingData = new BillingDataDto
            {
                FirstName = "ala",
                LastName = "zain",
                Email = "ali@gmail.com",
                PhoneNumber = "+92345xxxxxxxx",
                Address = "dumy"
            },
            SpecialReference = "phe4sjw11q-1xxxxxxxxx",
            NotificationUrl = "https://webhook.site/...",
            RedirectionUrl = "https://www.google.com/"
        };

        var json = JsonSerializer.Serialize(dto);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        Assert.Equal(2000, root.GetProperty("amount").GetInt32());
        Assert.Equal("EGP", root.GetProperty("currency").GetString());
        Assert.Equal(158, root.GetProperty("payment_methods")[0].GetInt32());
        Assert.Equal("phe4sjw11q-1xxxxxxxxx", root.GetProperty("special_reference").GetString());
        Assert.Equal("https://webhook.site/...", root.GetProperty("notification_url").GetString());
        Assert.Equal("https://www.google.com/", root.GetProperty("redirection_url").GetString());

        var items = root.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        var item0 = items[0];
        Assert.Equal("Item name", item0.GetProperty("name").GetString());
        Assert.Equal(2000, item0.GetProperty("amount").GetInt32());
        Assert.Equal("Item description", item0.GetProperty("description").GetString());
        Assert.Equal(1, item0.GetProperty("quantity").GetInt32());

        var billing = root.GetProperty("billing_data");
        Assert.Equal("ala", billing.GetProperty("first_name").GetString());
        Assert.Equal("zain", billing.GetProperty("last_name").GetString());
        Assert.Equal("ali@gmail.com", billing.GetProperty("email").GetString());
        Assert.Equal("+92345xxxxxxxx", billing.GetProperty("phone_number").GetString());
        Assert.Equal("dumy", billing.GetProperty("street").GetString());
    }

    private class CapturingHttpMessageHandler : HttpMessageHandler
    {
        public string? CapturedContent { get; private set; }
        private readonly HttpResponseMessage _response;

        public CapturingHttpMessageHandler(HttpResponseMessage response)
        {
            _response = response;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Content != null)
            {
                CapturedContent = await request.Content.ReadAsStringAsync(cancellationToken);
            }
            return _response;
        }
    }
}
