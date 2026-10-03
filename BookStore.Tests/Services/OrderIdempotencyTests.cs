using BookStore.Data;
using BookStore.Models;
using BookStore.Services.Implementation;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace BookStore.Tests.Services;

public class OrderIdempotencyTests : IDisposable
{
    private readonly ApplicationDbContext _context;
    private readonly OrderService _service;
    private readonly string _dbName;

    public OrderIdempotencyTests()
    {
        _dbName = $"BookStore_IdempTest_{Guid.NewGuid():N}";
        var connectionString = $"Server=(localdb)\\mssqllocaldb;Database={_dbName};Trusted_Connection=True;MultipleActiveResultSets=true;ConnectRetryCount=0";

        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString)
            .Options;

        _context = new ApplicationDbContext(options);
        _context.Database.EnsureCreated();

        var userManagerMock = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);

        _service = new OrderService(_context, userManagerMock.Object, NullLogger<OrderService>.Instance);
    }

    public void Dispose()
    {
        try
        {
            _context.Database.EnsureDeleted();
        }
        catch
        {
            // Best effort cleanup
        }
        _context.Dispose();
    }

    private async Task<Book> SeedBookAsync(int stockQuantity = 10, decimal price = 25m)
    {
        if (!await _context.Users.AnyAsync(u => u.Id == "user-A"))
        {
            _context.Users.Add(new ApplicationUser { Id = "user-A", UserName = "user-A", Email = "usera@example.com" });
        }
        if (!await _context.Users.AnyAsync(u => u.Id == "user-B"))
        {
            _context.Users.Add(new ApplicationUser { Id = "user-B", UserName = "user-B", Email = "userb@example.com" });
        }

        var category = new Category { Name = "Tech" };
        var publisher = new Publisher { Name = "Publisher A" };
        _context.Categories.Add(category);
        _context.Publishers.Add(publisher);
        await _context.SaveChangesAsync();

        var book = new Book
        {
            Title = "Idempotency in Distributed Systems",
            Price = price,
            StockQuantity = stockQuantity,
            Description = "A book about idempotency",
            CategoryId = category.CategoryId,
            PublisherId = publisher.PublisherId
        };
        _context.Books.Add(book);
        await _context.SaveChangesAsync();
        return book;
    }

    [Fact]
    public async Task PlaceOrder_FirstRequest_CreatesOrderDecrementsStockReturnsValidId()
    {
        // Arrange
        var book = await SeedBookAsync(stockQuantity: 10, price: 30m);
        var key = Guid.NewGuid();
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };

        // Act
        var orderId = await _service.PlaceOrder("user-A", cart, key);

        // Assert
        Assert.NotNull(orderId);
        Assert.True(orderId.Value > 0);

        var order = await _context.Orders
            .Include(o => o.OrderItems)
            .FirstOrDefaultAsync(o => o.OrderId == orderId.Value);

        Assert.NotNull(order);
        Assert.Equal("user-A", order.UserId);
        Assert.Equal(key, order.IdempotencyKey);
        Assert.Equal(60m, order.TotalAmount);
        Assert.Single(order.OrderItems);

        // Stock must be decremented exactly once
        var updatedBook = await _context.Books.AsNoTracking().FirstOrDefaultAsync(b => b.BookId == book.BookId);
        Assert.NotNull(updatedBook);
        Assert.Equal(8, updatedBook.StockQuantity);
    }

    [Fact]
    public async Task PlaceOrder_SameRequestRepeated_ReturnsSameOrderIdAndDecrementsStockOnlyOnce()
    {
        // Arrange
        var book = await SeedBookAsync(stockQuantity: 10, price: 20m);
        var key = Guid.NewGuid();
        var cart = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 3, Price = book.Price, ProductName = book.Title }
        };

        // Act - First submission
        var orderId1 = await _service.PlaceOrder("user-A", cart, key);

        // Act - Repeated submission with same user and same key
        var orderId2 = await _service.PlaceOrder("user-A", cart, key);

        // Assert
        Assert.NotNull(orderId1);
        Assert.NotNull(orderId2);
        Assert.Equal(orderId1.Value, orderId2.Value);

        // Only ONE order must exist for this user and idempotency key
        var orderCount = await _context.Orders.CountAsync(o => o.UserId == "user-A" && o.IdempotencyKey == key);
        Assert.Equal(1, orderCount);

        // Stock must be decremented only once (10 - 3 = 7)
        var updatedBook = await _context.Books.AsNoTracking().FirstOrDefaultAsync(b => b.BookId == book.BookId);
        Assert.NotNull(updatedBook);
        Assert.Equal(7, updatedBook.StockQuantity);
    }

    [Fact]
    public async Task PlaceOrder_DifferentIdempotencyKeys_TreatedAsSeparateSubmissions()
    {
        // Arrange
        var book = await SeedBookAsync(stockQuantity: 10, price: 15m);
        var keyX = Guid.NewGuid();
        var keyY = Guid.NewGuid();

        var cart1 = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };
        var cart2 = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };

        // Act
        var orderId1 = await _service.PlaceOrder("user-A", cart1, keyX);
        var orderId2 = await _service.PlaceOrder("user-A", cart2, keyY);

        // Assert
        Assert.NotNull(orderId1);
        Assert.NotNull(orderId2);
        Assert.NotEqual(orderId1.Value, orderId2.Value);

        var totalOrders = await _context.Orders.CountAsync(o => o.UserId == "user-A");
        Assert.Equal(2, totalOrders);

        // Stock decremented for both (10 - 2 - 2 = 6)
        var updatedBook = await _context.Books.AsNoTracking().FirstOrDefaultAsync(b => b.BookId == book.BookId);
        Assert.NotNull(updatedBook);
        Assert.Equal(6, updatedBook.StockQuantity);
    }

    [Fact]
    public async Task PlaceOrder_DifferentUsersSameKey_BothSucceedWithSeparateOrders()
    {
        // Arrange
        var book = await SeedBookAsync(stockQuantity: 10, price: 25m);
        var sharedKey = Guid.NewGuid();

        var cartUserA = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 1, Price = book.Price, ProductName = book.Title }
        };
        var cartUserB = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 1, Price = book.Price, ProductName = book.Title }
        };

        // Act
        var orderIdA = await _service.PlaceOrder("user-A", cartUserA, sharedKey);
        var orderIdB = await _service.PlaceOrder("user-B", cartUserB, sharedKey);

        // Assert
        Assert.NotNull(orderIdA);
        Assert.NotNull(orderIdB);
        Assert.NotEqual(orderIdA.Value, orderIdB.Value);

        var orderA = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderIdA.Value);
        var orderB = await _context.Orders.FirstOrDefaultAsync(o => o.OrderId == orderIdB.Value);

        Assert.NotNull(orderA);
        Assert.NotNull(orderB);
        Assert.Equal("user-A", orderA.UserId);
        Assert.Equal("user-B", orderB.UserId);
        Assert.Equal(sharedKey, orderA.IdempotencyKey);
        Assert.Equal(sharedKey, orderB.IdempotencyKey);

        // Total orders in DB should be 2
        var ordersCount = await _context.Orders.CountAsync();
        Assert.Equal(2, ordersCount);
    }

    [Fact]
    public async Task PlaceOrder_ConcurrentDuplicateSubmission_CreatesExactlyOneOrderAndDecrementsStockOnce()
    {
        // Arrange
        var book = await SeedBookAsync(stockQuantity: 10, price: 50m);
        var key = Guid.NewGuid();

        // Prepare two separate DbContext instances connecting to the same test database
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer($"Server=(localdb)\\mssqllocaldb;Database={_dbName};Trusted_Connection=True;MultipleActiveResultSets=true;ConnectRetryCount=0")
            .Options;

        using var context1 = new ApplicationDbContext(options);
        using var context2 = new ApplicationDbContext(options);

        var userManagerMock = new Mock<UserManager<ApplicationUser>>(
            Mock.Of<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);

        var service1 = new OrderService(context1, userManagerMock.Object, NullLogger<OrderService>.Instance);
        var service2 = new OrderService(context2, userManagerMock.Object, NullLogger<OrderService>.Instance);

        var cart1 = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };
        var cart2 = new List<OrderItemVM>
        {
            new OrderItemVM { ProductId = book.BookId, Quantity = 2, Price = book.Price, ProductName = book.Title }
        };

        // Act: Execute concurrently
        var task1 = Task.Run(() => service1.PlaceOrder("user-A", cart1, key));
        var task2 = Task.Run(() => service2.PlaceOrder("user-A", cart2, key));

        var results = await Task.WhenAll(task1, task2);

        // Assert
        Assert.NotNull(results[0]);
        Assert.NotNull(results[1]);
        Assert.Equal(results[0]!.Value, results[1]!.Value);

        // Exactly one order exists in the database
        var orders = await _context.Orders.Where(o => o.UserId == "user-A" && o.IdempotencyKey == key).ToListAsync();
        Assert.Single(orders);

        // Stock was decremented exactly once (10 - 2 = 8)
        var updatedBook = await _context.Books.AsNoTracking().FirstOrDefaultAsync(b => b.BookId == book.BookId);
        Assert.NotNull(updatedBook);
        Assert.Equal(8, updatedBook.StockQuantity);
    }
}
