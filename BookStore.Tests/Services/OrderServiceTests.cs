using BookStore.Data;
using Xunit;
using BookStore.Models;
using BookStore.Services.Implementation;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace BookStore.Tests.Services;

public class OrderServiceTests : IDisposable
{
    private readonly ApplicationDbContext _context;
    private readonly OrderService _service;

    public OrderServiceTests()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .ConfigureWarnings(w => w.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        _context = new ApplicationDbContext(options);

        var userManagerMock = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);

        _service = new OrderService(_context, userManagerMock.Object, NullLogger<OrderService>.Instance);
    }

    public void Dispose() => _context.Dispose();

    // ──────────────────────────────────────────────────────────────────
    // AddToCart
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AddToCart_BookNotFound_ReturnsFalse()
    {
        // Arrange
        var cart = new List<OrderItemVM>();

        // Act
        var result = await _service.AddToCart(9999, cart);

        // Assert
        Assert.False(result);
        Assert.Empty(cart);
    }

    [Fact]
    public async Task AddToCart_NewItem_AddsToCart()
    {
        // Arrange
        var book = new Book { Title = "C# in Depth", Price = 39.99m, StockQuantity = 10, Description = "", CategoryId = 1, PublisherId = 1 };
        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        var cart = new List<OrderItemVM>();

        // Act
        var result = await _service.AddToCart(book.BookId, cart);

        // Assert
        Assert.True(result);
        Assert.Single(cart);
        Assert.Equal(1, cart[0].Quantity);
        Assert.Equal(book.BookId, cart[0].ProductId);
    }

    [Fact]
    public async Task AddToCart_ExistingItem_IncrementsQuantity()
    {
        // Arrange
        var book = new Book { Title = "DDIA", Price = 49.99m, StockQuantity = 10, Description = "", CategoryId = 1, PublisherId = 1 };
        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };

        // Act
        var result = await _service.AddToCart(book.BookId, cart);

        // Assert
        Assert.True(result);
        Assert.Single(cart);
        Assert.Equal(3, cart[0].Quantity);
    }

    [Fact]
    public async Task AddToCart_ExceedsStock_ReturnsFalse()
    {
        // Arrange
        var book = new Book { Title = "Rare Book", Price = 99m, StockQuantity = 2, Description = "", CategoryId = 1, PublisherId = 1 };
        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        // Cart already holds the max quantity
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };

        // Act
        var result = await _service.AddToCart(book.BookId, cart);

        // Assert
        Assert.False(result);
        Assert.Equal(2, cart[0].Quantity); // unchanged
    }

    [Fact]
    public async Task AddToCart_MultipleQuantity_AddsToCartWithCustomQuantity()
    {
        // Arrange
        var book = new Book { Title = "Custom Book", Price = 10m, StockQuantity = 5, Description = "", CategoryId = 1, PublisherId = 1 };
        _context.Books.Add(book);
        await _context.SaveChangesAsync();

        var cart = new List<OrderItemVM>();

        // Act
        var result = await _service.AddToCart(book.BookId, cart, 3);

        // Assert
        Assert.True(result);
        Assert.Single(cart);
        Assert.Equal(3, cart[0].Quantity);
    }

    // ──────────────────────────────────────────────────────────────────
    // PlaceOrder
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PlaceOrder_EmptyCart_ReturnsNull()
    {
        // Act
        var result = await _service.PlaceOrder("user-1", new List<OrderItemVM>());

        // Assert
        Assert.Null(result);
    }

    private (ApplicationDbContext Context, OrderService Service, Action Cleanup) CreateRelationalContext()
    {
        var dbName = $"BookStore_OrderTest_{Guid.NewGuid():N}";
        var connectionString = $"Server=(localdb)\\mssqllocaldb;Database={dbName};Trusted_Connection=True;MultipleActiveResultSets=true;ConnectRetryCount=0";
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString)
            .Options;
        var context = new ApplicationDbContext(options);
        context.Database.EnsureCreated();
        var userManagerMock = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
        var service = new OrderService(context, userManagerMock.Object, NullLogger<OrderService>.Instance);
        return (context, service, () =>
        {
            try { context.Database.EnsureDeleted(); } catch { }
            context.Dispose();
        });
    }

    [Fact]
    public async Task PlaceOrder_ValidCart_CreatesOrderAndReturnsId()
    {
        var (relContext, relService, cleanup) = CreateRelationalContext();
        try
        {
            var user = new ApplicationUser { Id = "user-1", UserName = "user-1", Email = "user1@example.com" };
            var category = new Category { Name = "Tech" };
            var publisher = new Publisher { Name = "Publisher" };
            relContext.Users.Add(user);
            relContext.Categories.Add(category);
            relContext.Publishers.Add(publisher);
            await relContext.SaveChangesAsync();

            var book = new Book
            {
                Title = "Refactoring",
                Price = 45m,
                StockQuantity = 5,
                Description = "",
                CategoryId = category.CategoryId,
                PublisherId = publisher.PublisherId
            };
            relContext.Books.Add(book);
            await relContext.SaveChangesAsync();

            var cart = new List<OrderItemVM>
            {
                new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
            };

            // Act
            var orderId = await relService.PlaceOrder("user-1", cart);

            // Assert
            Assert.NotNull(orderId);
            var order = await relContext.Orders.Include(o => o.OrderItems).FirstOrDefaultAsync(o => o.OrderId == orderId);
            Assert.NotNull(order);
            Assert.Single(order!.OrderItems);
            Assert.Equal(90m, order.TotalAmount);

            // Stock should be decremented
            var updatedBook = await relContext.Books.AsNoTracking().FirstOrDefaultAsync(b => b.BookId == book.BookId);
            Assert.NotNull(updatedBook);
            Assert.Equal(3, updatedBook.StockQuantity);
        }
        finally
        {
            cleanup();
        }
    }

    [Fact]
    public async Task PlaceOrder_InsufficientStock_ReturnsNull()
    {
        var (relContext, relService, cleanup) = CreateRelationalContext();
        try
        {
            var category = new Category { Name = "Tech" };
            var publisher = new Publisher { Name = "Publisher" };
            relContext.Categories.Add(category);
            relContext.Publishers.Add(publisher);
            await relContext.SaveChangesAsync();

            var book = new Book
            {
                Title = "Scarce Book",
                Price = 20m,
                StockQuantity = 1,
                Description = "",
                CategoryId = category.CategoryId,
                PublisherId = publisher.PublisherId
            };
            relContext.Books.Add(book);
            await relContext.SaveChangesAsync();

            var cart = new List<OrderItemVM>
            {
                new OrderItemVM { ProductId = book.BookId, Quantity = 5, Price = book.Price, ProductName = book.Title }
            };

            // Act
            var result = await relService.PlaceOrder("user-1", cart);

            // Assert
            Assert.Null(result);
            // No order should have been persisted
            Assert.Equal(0, await relContext.Orders.CountAsync());
        }
        finally
        {
            cleanup();
        }
    }

    // ──────────────────────────────────────────────────────────────────
    // IsOrderPaidAsync
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task IsOrderPaidAsync_OrderNotFound_ReturnsFalse()
    {
        // Act
        var result = await _service.IsOrderPaidAsync(9999);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task IsOrderPaidAsync_OrderPaid_ReturnsTrue()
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
            PaymentMethod = PaymentMethod.Visa
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.IsOrderPaidAsync(order.OrderId);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task IsOrderPaidAsync_OrderPending_ReturnsFalse()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 30m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 30m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Cash
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.IsOrderPaidAsync(order.OrderId);

        // Assert
        Assert.False(result);
    }

    // ──────────────────────────────────────────────────────────────────
    // RemoveFromCart
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public void RemoveFromCart_ItemNotInCart_ReturnsFalse()
    {
        // Arrange
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = 1, Quantity = 1, Price = 10m, ProductName = "Book A" }
        };

        // Act
        var result = _service.RemoveFromCart(9999, cart);

        // Assert
        Assert.False(result);
        Assert.Single(cart); // cart unchanged
    }

    [Fact]
    public void RemoveFromCart_ItemExists_RemovesFromCart()
    {
        // Arrange
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = 42, Quantity = 2, Price = 15m, ProductName = "Book B" }
        };

        // Act
        var result = _service.RemoveFromCart(42, cart);

        // Assert
        Assert.True(result);
        Assert.Empty(cart);
    }

    [Fact]
    public void RemoveFromCart_MultipleItems_RemovesOnlyTarget()
    {
        // Arrange
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = 1, Quantity = 1, Price = 10m, ProductName = "Book A" },
            new OrderItemVM { ProductId = 2, Quantity = 3, Price = 20m, ProductName = "Book B" }
        };

        // Act
        var result = _service.RemoveFromCart(1, cart);

        // Assert
        Assert.True(result);
        Assert.Single(cart);
        Assert.Equal(2, cart[0].ProductId); // Book B remains
    }

    // ──────────────────────────────────────────────────────────────────
    // UpdatePaymentMethodAsync
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task UpdatePaymentMethodAsync_ValidOrder_UpdatesPaymentMethod()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 100m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        var payment = new Payment
        {
            OrderId = order.OrderId,
            Amount = 100m,
            PaymentStatus = PaymentStatus.Pending,
            PaymentMethod = PaymentMethod.Cash
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.UpdatePaymentMethodAsync(order.OrderId, order.UserId, PaymentMethod.Paymob);

        // Assert
        Assert.True(result);
        var updatedPayment = await _context.Payments.FirstOrDefaultAsync(p => p.OrderId == order.OrderId);
        Assert.NotNull(updatedPayment);
        Assert.Equal(PaymentMethod.Paymob, updatedPayment.PaymentMethod);
    }

    [Fact]
    public async Task UpdatePaymentMethodAsync_UserDoesNotOwnOrder_ReturnsFalseAndDoesNotModify()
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
            PaymentMethod = PaymentMethod.Cash
        };
        _context.Payments.Add(payment);
        await _context.SaveChangesAsync();

        // Act: Attacker attempts to modify victim's order
        var result = await _service.UpdatePaymentMethodAsync(order.OrderId, "attacker-user", PaymentMethod.Paymob);

        // Assert
        Assert.False(result);
        var originalPayment = await _context.Payments.FirstOrDefaultAsync(p => p.OrderId == order.OrderId);
        Assert.NotNull(originalPayment);
        Assert.Equal(PaymentMethod.Cash, originalPayment.PaymentMethod); // Unchanged
    }

    [Fact]
    public async Task UpdatePaymentMethodAsync_OrderDoesNotExist_ReturnsFalse()
    {
        // Act
        var result = await _service.UpdatePaymentMethodAsync(9999, "any-user", PaymentMethod.Paymob);

        // Assert
        Assert.False(result);
    }

    // ──────────────────────────────────────────────────────────────────
    // OrderBelongsToUserAsync
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OrderBelongsToUserAsync_UserOwnsOrder_ReturnsTrue()
    {
        // Arrange
        var order = new Order { UserId = "user-1", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.OrderBelongsToUserAsync(order.OrderId, "user-1");

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task OrderBelongsToUserAsync_UserDoesNotOwnOrder_ReturnsFalse()
    {
        // Arrange
        var order = new Order { UserId = "victim-user", OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        // Act
        var result = await _service.OrderBelongsToUserAsync(order.OrderId, "attacker-user");

        // Assert
        Assert.False(result);
    }

    [Fact]
    public async Task OrderBelongsToUserAsync_OrderDoesNotExist_ReturnsFalse()
    {
        // Act
        var result = await _service.OrderBelongsToUserAsync(9999, "user-1");

        // Assert
        Assert.False(result);
    }

    // ──────────────────────────────────────────────────────────────────
    // PrepareCheckOutVMAsync (Checkout GET IDOR Protection)
    // ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task PrepareCheckOutVMAsync_UserOwnsOrder_ReturnsVM()
    {
        // Arrange
        var user = new ApplicationUser { Id = "user-1", UserName = "testuser", Email = "test@example.com" };
        var order = new Order { UserId = user.Id, OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        // Act
        var vm = await _service.PrepareCheckOutVMAsync(order.OrderId, user);

        // Assert
        Assert.NotNull(vm);
        Assert.Equal(order.OrderId, vm.OrderId);
    }

    [Fact]
    public async Task PrepareCheckOutVMAsync_UserDoesNotOwnOrder_ReturnsNull()
    {
        // Arrange
        var victim = new ApplicationUser { Id = "victim-user", UserName = "victim" };
        var attacker = new ApplicationUser { Id = "attacker-user", UserName = "attacker" };
        var order = new Order { UserId = victim.Id, OrderDate = DateTime.UtcNow, TotalAmount = 50m };
        _context.Orders.Add(order);
        await _context.SaveChangesAsync();

        // Act: Attacker attempts to prepare VM for victim's order
        var vm = await _service.PrepareCheckOutVMAsync(order.OrderId, attacker);

        // Assert
        Assert.Null(vm);
    }
}
