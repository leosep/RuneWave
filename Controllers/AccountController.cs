using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using RuneWave.Models;
using System.Threading.Tasks;

namespace RuneWave.Controllers;

[AllowAnonymous]
public class AccountController : Controller
{
    private readonly UserManager<IdentityUser> _userManager;
    private readonly SignInManager<IdentityUser> _signInManager;

    /// <summary>Setting "AllowRegistration": false closes sign-ups.</summary>
    private readonly bool _allowRegistration;

    public AccountController(UserManager<IdentityUser> userManager, SignInManager<IdentityUser> signInManager, IConfiguration configuration)
    {
        _allowRegistration = configuration.GetValue("AllowRegistration", true);
        _userManager = userManager;
        _signInManager = signInManager;
    }

    [HttpGet]
    public IActionResult Register()
    {
        return _allowRegistration ? View() : NotFound();
    }

    [HttpPost]
    [EnableRateLimiting("account")]
    public async Task<IActionResult> Register(string email, string password)
    {
        if (!_allowRegistration)
        {
            return NotFound();
        }
        ViewBag.Email = email;
        if (!ModelState.IsValid)
        {
            return View();
        }
        var user = new IdentityUser { UserName = email, Email = email };
        var result = await _userManager.CreateAsync(user, password);
        if (result.Succeeded)
        {
            await _signInManager.SignInAsync(user, isPersistent: false);
            return RedirectToAction("Index", "Home");
        }
        foreach (var error in result.Errors)
        {
            ModelState.AddModelError(string.Empty, error.Description);
        }
        return View();
    }

    [HttpGet]
    public IActionResult Login()
    {
        return View();
    }

    [HttpPost]
    [EnableRateLimiting("account")]
    public async Task<IActionResult> Login(string email, string password, bool rememberMe, string? returnUrl = null)
    {
        ViewBag.Email = email;
        if (!ModelState.IsValid)
        {
            return View();
        }
        var result = await _signInManager.PasswordSignInAsync(email, password, rememberMe, lockoutOnFailure: true);
        if (result.Succeeded)
        {
            return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToAction("Index", "Home");
        }
        // The same text whether or not the account exists or is locked, so it reveals neither.
        ModelState.AddModelError(string.Empty, "Incorrect email or password. After several failed attempts, wait 5 minutes.");
        return View();
    }

    [HttpPost]
    public async Task<IActionResult> Logout()
    {
        await _signInManager.SignOutAsync();
        return RedirectToAction("Index", "Home");
    }
}