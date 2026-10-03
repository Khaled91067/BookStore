using BookStore.Services.Implementation;
using BookStore.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BookStore.Areas.Admin.Controllers
{
    [Authorize(Roles = "Admin")]
    [Area("Admin")]
    public class BookController : Controller
    {
        private readonly BookService _bookService;
        private readonly ILogger<BookController> _logger;

        public BookController(BookService bookService, ILogger<BookController> logger)
        {
            _bookService = bookService;
            _logger = logger;
        }

        [HttpGet]
        public async Task<IActionResult> Index(string? search, int page = 1)
        {
            var booksPage = await _bookService.GetAllBooksAsync(search, page);
            return View(booksPage);
        }

        [HttpGet]
        public async Task<IActionResult> AddEdit(int id, string? returnUrl)
        {
            BookVM? vm = await _bookService.GetAddEdit(id);

            if (vm == null)
                return NotFound();

            ViewBag.ReturnUrl = returnUrl;
            return View(vm);
        }

        [HttpPost]
        public async Task<IActionResult> AddEdit(BookVM vm, string? returnUrl)
        {
            if (!ModelState.IsValid)
            {
                var errors = string.Join("; ", ModelState.Values
                    .SelectMany(v => v.Errors)
                    .Select(e => e.ErrorMessage));
                _logger.LogWarning("Book AddEdit validation failed for book {BookId}: {Errors}", vm.BookId, errors);

                await _bookService.LoadDataAsync(vm);
                ViewBag.ReturnUrl = returnUrl;
                return View(vm);
            }

            if (!await _bookService.SaveAsync(vm))
            {
                return NotFound();
            }

            if (!string.IsNullOrEmpty(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }
            return RedirectToAction(nameof(Index));
        }

        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Delete(int id, string? returnUrl)
        {
            if (!await _bookService.DeleteAsync(id))
            {
                TempData["Error"] = "Book could not be deleted because it is associated with existing orders or does not exist.";
                if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
                {
                    return LocalRedirect(returnUrl);
                }
                return RedirectToAction(nameof(Index));
            }

            TempData["Success"] = "Book deleted successfully.";
            if (!string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl))
            {
                return LocalRedirect(returnUrl);
            }
            return RedirectToAction(nameof(Index));
        }
    }
}
