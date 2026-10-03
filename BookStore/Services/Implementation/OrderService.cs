using BookStore.Data;
using BookStore.Models;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace BookStore.Services.Implementation
{
    public class OrderService
    {
        private readonly ApplicationDbContext _context;
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly ILogger<OrderService> _logger;

        public OrderService(ApplicationDbContext context, UserManager<ApplicationUser> userManager, ILogger<OrderService> logger)
        {
            _context = context;
            _userManager = userManager;
            _logger = logger;
        }

        public async Task<bool> AddToCart(int bookId, List<OrderItemVM> cart, int quantity = 1)
        {
            var book = await _context.Books.FindAsync(bookId);

            if (book == null)
            {
                _logger.LogWarning("AddToCart: Book not found {BookId}", bookId);
                return false;
            }

            var item = cart.FirstOrDefault(x => x.ProductId == bookId);

            if (item != null)
            {
                if (item.Quantity + quantity > book.StockQuantity)
                {
                    _logger.LogWarning("AddToCart blocked for book {BookId} '{Title}': stock limit {StockQuantity}", bookId, book.Title, book.StockQuantity);
                    return false;
                }

                item.Quantity += quantity;
            }
            else
            {
                if (quantity > book.StockQuantity)
                {
                    _logger.LogWarning("AddToCart blocked for book {BookId} '{Title}': stock limit {StockQuantity}", bookId, book.Title, book.StockQuantity);
                    return false;
                }

                cart.Add(new OrderItemVM
                {
                    ProductId = book.BookId,
                    ProductName = book.Title,
                    Price = book.Price,
                    Quantity = quantity
                });
            }

            _logger.LogDebug("Book {BookId} '{Title}' added/updated in cart with quantity {Quantity}", bookId, book.Title, quantity);
            return true;
        }

        public bool RemoveFromCart(int bookId, List<OrderItemVM> cart)
        {
            var item = cart.FirstOrDefault(x => x.ProductId == bookId);
            if (item == null)
            {
                _logger.LogWarning("RemoveFromCart: item {BookId} not found in cart", bookId);
                return false;
            }

            cart.Remove(item);
            _logger.LogDebug("Book {BookId} removed from cart", bookId);
            return true;
        }

        public Task<int?> PlaceOrder(string userId, List<OrderItemVM> cart)
        {
            return PlaceOrder(userId, cart, Guid.NewGuid());
        }

        public async Task<int?> PlaceOrder(string userId, List<OrderItemVM>? cart, Guid idempotencyKey)
        {
            if (string.IsNullOrWhiteSpace(userId) || idempotencyKey == Guid.Empty)
            {
                _logger.LogWarning("PlaceOrder called with invalid userId or idempotencyKey");
                return null;
            }

            // Check for existing order for this user and idempotency key
            var existingOrder = await _context.Orders
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == idempotencyKey);

            if (existingOrder != null)
            {
                _logger.LogInformation("Idempotent hit: existing order {OrderId} returned for user {UserId} with key {Key}",
                    existingOrder.OrderId, userId, idempotencyKey);
                return existingOrder.OrderId;
            }

            // For a genuinely new request, all existing checkout validation must still execute normally:
            if (cart == null || !cart.Any())
            {
                _logger.LogWarning("PlaceOrder called with empty cart for user {UserId}", userId);
                return null;
            }

            if (cart.Any(i => i.Quantity <= 0 || i.ProductId <= 0))
            {
                _logger.LogWarning("PlaceOrder rejected: invalid quantity or product ID in cart for user {UserId}", userId);
                return null;
            }

            _logger.LogInformation("Placing order for user {UserId}, {ItemCount} item(s)", userId, cart.Count);

            await using var transaction = await _context.Database.BeginTransactionAsync();
            try
            {
                var bookIds = cart.Select(c => c.ProductId).Distinct().ToList();

                var books = await _context.Books
                    .AsNoTracking()
                    .Where(b => bookIds.Contains(b.BookId))
                    .ToDictionaryAsync(b => b.BookId);

                foreach (var id in bookIds)
                {
                    if (!books.ContainsKey(id))
                    {
                        _logger.LogWarning("PlaceOrder aborted: book {BookId} not found", id);
                        await transaction.RollbackAsync();
                        return null;
                    }
                }

                var consolidatedQuantities = cart
                    .GroupBy(i => i.ProductId)
                    .ToDictionary(g => g.Key, g => g.Sum(i => i.Quantity));

                foreach (var (bookId, requestedQty) in consolidatedQuantities)
                {
                    int affected = await _context.Books
                        .Where(b => b.BookId == bookId && b.StockQuantity >= requestedQty)
                        .ExecuteUpdateAsync(s => s.SetProperty(b => b.StockQuantity, b => b.StockQuantity - requestedQty));

                    if (affected == 0)
                    {
                        var book = books[bookId];
                        _logger.LogWarning("PlaceOrder rejected: insufficient stock for book {BookId} '{Title}' (requested {Requested}, available {Available})",
                            bookId, book.Title, requestedQty, book.StockQuantity);
                        await transaction.RollbackAsync();
                        return null;
                    }
                }

                Order order = new Order
                {
                    OrderDate = DateTime.UtcNow,
                    UserId = userId,
                    IdempotencyKey = idempotencyKey,
                    OrderItems = new List<OrderItem>()
                };

                foreach (var item in cart)
                {
                    var authoritativePrice = books[item.ProductId].Price;

                    if (item.Price != authoritativePrice)
                    {
                        _logger.LogInformation("Cart price difference detected for book {BookId} '{Title}': cart price {CartPrice:C}, authoritative price {AuthoritativePrice:C}. Applying authoritative price.",
                            item.ProductId, books[item.ProductId].Title, item.Price, authoritativePrice);
                    }

                    order.OrderItems.Add(new OrderItem
                    {
                        BookId = item.ProductId,
                        Quantity = item.Quantity,
                        Price = authoritativePrice
                    });
                }

                order.TotalAmount = order.OrderItems.Sum(i => i.Price * i.Quantity);

                Payment payment = new Payment
                {
                    Order = order,
                    Amount = order.TotalAmount,
                    PaymentStatus = PaymentStatus.Pending,
                    PaymentMethod = PaymentMethod.Cash
                };

                _context.Orders.Add(order);
                _context.Payments.Add(payment);

                await _context.SaveChangesAsync();

                await transaction.CommitAsync();

                _logger.LogInformation("Order {OrderId} placed for user {UserId}, total {TotalAmount:C}", order.OrderId, userId, order.TotalAmount);
                return order.OrderId;
            }
            catch (DbUpdateException dbEx)
            {
                try
                {
                    await transaction.RollbackAsync();
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogError(rollbackEx, "Transaction rollback failed after DbUpdateException for user {UserId}", userId);
                }

                // Concurrency race: check if the duplicate is for this user and idempotency key
                var concurrentOrder = await _context.Orders
                    .AsNoTracking()
                    .FirstOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == idempotencyKey);

                if (concurrentOrder != null)
                {
                    _logger.LogInformation("Concurrent duplicate resolved: order {OrderId} returned for user {UserId} with key {Key}",
                        concurrentOrder.OrderId, userId, idempotencyKey);
                    return concurrentOrder.OrderId;
                }

                _logger.LogError(dbEx, "DbUpdateException during PlaceOrder for user {UserId}", userId);
                return null;
            }
            catch (Exception ex)
            {
                try
                {
                    await transaction.RollbackAsync();
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogError(rollbackEx, "Transaction rollback failed for user {UserId}", userId);
                }

                _logger.LogError(ex, "PlaceOrder failed unexpectedly for user {UserId}", userId);
                return null;
            }
        }

        public async Task<int?> GetExistingOrderIdAsync(string userId, Guid idempotencyKey)
        {
            if (string.IsNullOrWhiteSpace(userId) || idempotencyKey == Guid.Empty)
                return null;

            var order = await _context.Orders
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.UserId == userId && o.IdempotencyKey == idempotencyKey);

            return order?.OrderId;
        }

        public async Task<CheckOutVM?> PrepareCheckOutVMAsync(int id, ApplicationUser user)
        {
            var order = await _context.Orders.Where(o => o.OrderId == id && o.UserId == user.Id)
                                             .Include(o => o.OrderItems)
                                             .ThenInclude(i => i.Book)
                                             .FirstOrDefaultAsync();
            if (order == null)
            {
                _logger.LogWarning("Checkout order {OrderId} not found or does not belong to user {UserId}", id, user.Id);
                return null;
            }

            CheckOutVM vm = new CheckOutVM
            {
                OrderId = order.OrderId,
                IdempotencyKey = order.IdempotencyKey,
                Address = user.Address ?? string.Empty,
                PhoneNumber = user.PhoneNumber ?? string.Empty,
                Email = user.Email ?? string.Empty,
                FirstName = user.FirstName ?? string.Empty,
                LastName = user.LastName ?? string.Empty,

                OrderItems = order.OrderItems.Select(i => new OrderItemVM
                {
                    ProductId = i.BookId,
                    ProductName = i.Book != null ? i.Book.Title : string.Empty,
                    ImageUrl = i.Book != null ? i.Book.ImageUrl : null,
                    Price = i.Price,
                    Quantity = i.Quantity
                }).ToList()
            };

            return vm;
        }

        public async Task<bool> ReloadCheckoutOrderItemsAsync(CheckOutVM vm, int orderId, string userId)
        {
            if (orderId <= 0 || string.IsNullOrWhiteSpace(userId))
            {
                return false;
            }

            var order = await _context.Orders
                .AsNoTracking()
                .Where(o => o.OrderId == orderId && o.UserId == userId)
                .Include(o => o.OrderItems)
                .ThenInclude(i => i.Book)
                .FirstOrDefaultAsync();

            if (order == null || order.OrderItems == null || !order.OrderItems.Any())
            {
                _logger.LogWarning("ReloadCheckoutOrderItemsAsync: order {OrderId} not found, empty, or not owned by user {UserId}", orderId, userId);
                return false;
            }

            vm.OrderId = orderId;
            vm.OrderItems = order.OrderItems.Select(i => new OrderItemVM
            {
                ProductId = i.BookId,
                ProductName = i.Book != null ? i.Book.Title : string.Empty,
                ImageUrl = i.Book != null ? i.Book.ImageUrl : null,
                Price = i.Price,
                Quantity = i.Quantity
            }).ToList();

            return true;
        }

        public async Task<List<OrderVM>> GetUserOrdersAsync(string userId, string? searchTerm)
        {
            var query = _context.Orders
               .Where(o => o.UserId == userId);

            if (!string.IsNullOrWhiteSpace(searchTerm))
            {
                query = query.Where(o =>
                    o.OrderItems.Any(i =>
                        i.Book != null && i.Book.Title.Contains(searchTerm)));
            }

            return await query
                .OrderByDescending(o => o.OrderDate)
                .Select(o => new OrderVM
                {
                    OrderId = o.OrderId,
                    OrderDate = o.OrderDate,
                    CustomerName = o.User != null ? (o.User.UserName ?? string.Empty) : string.Empty,
                    TotalAmount = o.OrderItems.Sum(i => i.Price * i.Quantity),
                    PaymentStatus = o.Payments.Where(p => p.OrderId == o.OrderId)
                                              .OrderByDescending(p => p.CreatedAt)
                                              .Select(p => p.PaymentStatus)
                                              .FirstOrDefault(),

                    OrderItems = o.OrderItems.Select(i => new OrderItemVM
                    {
                        ProductId = i.BookId,
                        ProductName = i.Book != null ? i.Book.Title : string.Empty,
                        ImageUrl = i.Book != null ? i.Book.ImageUrl : null,
                        Quantity = i.Quantity,
                        Price = i.Price
                    }).ToList()
                })
                .ToListAsync();
        }

        public async Task<bool> IsOrderPaidAsync(int orderId)
        {
            return await _context.Payments
                .AnyAsync(p => p.OrderId == orderId && p.PaymentStatus == PaymentStatus.Succeeded);
        }

        public async Task<bool> OrderBelongsToUserAsync(int orderId, string userId)
        {
            return await _context.Orders
                .AnyAsync(o => o.OrderId == orderId && o.UserId == userId);
        }

        public async Task<bool> UpdatePaymentMethodAsync(int orderId, string userId, PaymentMethod method)
        {
            var payment = await _context.Payments
                .Where(p => p.OrderId == orderId && p.Order.UserId == userId)
                .OrderByDescending(p => p.PaymentId)
                .FirstOrDefaultAsync();

            if (payment == null)
            {
                _logger.LogWarning("UpdatePaymentMethod failed: order {OrderId} not found or does not belong to user {UserId}", orderId, userId);
                return false;
            }

            payment.PaymentMethod = method;
            await _context.SaveChangesAsync();
            return true;
        }

        public async Task UpdateUserAddressAsync(ApplicationUser user, CheckOutVM vm)
        {
            if (user == null)
                return;

            bool changed =
                !string.Equals(user.FirstName, vm.FirstName, StringComparison.Ordinal) ||
                !string.Equals(user.LastName, vm.LastName, StringComparison.Ordinal) ||
                !string.Equals(user.Address, vm.Address, StringComparison.Ordinal) ||
                !string.Equals(user.PhoneNumber, vm.PhoneNumber, StringComparison.Ordinal);

            if (!changed)
                return;

            user.FirstName = vm.FirstName;
            user.LastName = vm.LastName;
            user.Address = vm.Address;
            user.PhoneNumber = vm.PhoneNumber;

            await _userManager.UpdateAsync(user);
        }
    }
}
