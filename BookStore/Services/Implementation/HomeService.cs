using BookStore.Data;
using BookStore.Models;
using BookStore.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace BookStore.Services.Implementation
{
    public class HomeService
    {

        private readonly ApplicationDbContext _context;
        private readonly ILogger<HomeService> _logger;
        private readonly IMemoryCache _cache;

        public HomeService(ApplicationDbContext context, ILogger<HomeService> logger, IMemoryCache cache)
        {
            _context = context;
            _logger = logger;
            _cache = cache;
        }

        public async Task<HomeVM> GetHomeDataAsync()
        {
            return (await _cache.GetOrCreateAsync(CacheKeys.HomeData, async entry =>
            {
                entry.SlidingExpiration = TimeSpan.FromMinutes(5);

                var featuredBooks = await _context.Books
                    .AsNoTracking()
                    .Include(b => b.Category)
                    .Include(b => b.BookAuthors)
                    .ThenInclude(ba => ba.Author)
                    .OrderByDescending(b => b.BookId) // newest 4 books
                    .Take(4)
                    .ToListAsync();

                var categoryData = await _context.Categories
                    .AsNoTracking()
                    .Select(c => new
                    {
                        c.CategoryId,
                        c.Name,
                        c.ImageUrl,
                        BookCount = c.Books != null ? c.Books.Count : 0
                    })
                    .ToListAsync();

                var categories = categoryData.Select(c => new Category
                {
                    CategoryId = c.CategoryId,
                    Name = c.Name,
                    ImageUrl = c.ImageUrl,
                    Books = new List<Book>(new Book[c.BookCount])
                }).ToList();

                var featuredAuthors = await _context.Authors
                    .AsNoTracking()
                    .Include(a => a.BookAuthors)
                    .Take(4)
                    .ToListAsync();

                _logger.LogDebug("Home page data loaded from database: {BookCount} books, {CategoryCount} categories, {AuthorCount} authors",
                    featuredBooks.Count, categories.Count, featuredAuthors.Count);

                return new HomeVM
                {
                    FeaturedBooks = featuredBooks,
                    Categories = categories,
                    FeaturedAuthors = featuredAuthors
                };
            }))!;
        }
    }
}
