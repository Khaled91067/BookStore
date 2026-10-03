using BookStore.Areas.Admin.Models;
using BookStore.Models;
using BookStore.Services.Implementation;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace BookStore.Areas.Admin.Controllers
{
    [Authorize(Roles = "Admin")]
    [Area("Admin")]
    public class UserController : Controller
    {
        private readonly UserService _userService;
        private readonly ILogger<UserController> _logger;

        public UserController(
            UserService userService,
            ILogger<UserController> logger)
        {
            _userService = userService;
            _logger = logger;
        }

        public async Task<IActionResult> Index()
        {
            UserVM model = await _userService.GetUsersAsync();
            return View(model);
        }

        [HttpPost]
        public async Task<IActionResult> Delete(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                ModelState.AddModelError("", "Invalid user ID.");
                return View("Index", await _userService.GetUsersAsync());
            }

            IdentityResult result = await _userService.DeleteUserByIdAsync(id);

            if (!result.Succeeded)
            {
                _logger.LogWarning("Delete user {UserId} failed: {Errors}", id,
                    string.Join(", ", result.Errors.Select(e => e.Description)));

                foreach (IdentityError error in result.Errors)
                {
                    ModelState.AddModelError("", error.Description);
                }

                return View("Index", await _userService.GetUsersAsync());
            }
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> AddToRole(string id, string roleName)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(roleName))
            {
                return NotFound();
            }

            if (!await _userService.AddUserToRoleAsync(id, roleName))
            {
                return NotFound();
            }

            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> RemoveFromRole(string id, string roleName)
        {
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(roleName))
            {
                return NotFound();
            }

            await _userService.RemoveUserFromRoleAsync(id, roleName);
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> CreateRole(string roleName)
        {
            if (string.IsNullOrWhiteSpace(roleName))
            {
                ModelState.AddModelError("", "Role name is required.");
                return View("Index", await _userService.GetUsersAsync());
            }

            if (!await _userService.CreateRoleAsync(roleName.Trim()))
            {
                ModelState.AddModelError("", "role already exists");
                return View("Index", await _userService.GetUsersAsync());
            }
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> CreateAdminRole()
        {
            _logger.LogInformation("CreateAdminRole utility action invoked");
            await _userService.CreateAdminRoleAsync();
            return RedirectToAction("Index");
        }

        [HttpPost]
        public async Task<IActionResult> DeleteRole(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                ModelState.AddModelError("", "Invalid role ID.");
                return View("Index", await _userService.GetUsersAsync());
            }

            if (!await _userService.DeleteRoleByIdAsync(id))
            {
                ModelState.AddModelError("", "Failed to delete role. Role not found.");
                return View("Index", await _userService.GetUsersAsync());
            }
            return RedirectToAction("Index");
        }
    }
}
