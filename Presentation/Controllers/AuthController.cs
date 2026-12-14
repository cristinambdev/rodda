using Business.Services;
using Data.Entities;
using Domain.Extensions;
using Domain.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Google;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Presentation.Models;
using System.Security.Claims;

namespace Presentation.Controllers;

public class AuthController(
    IAuthService authService,
    UserManager<UserEntity> userManager,
    SignInManager<UserEntity> signInManager,
    IAuthenticationSchemeProvider authenticationSchemes) : Controller
{
    private readonly IAuthService _authService = authService;
    private readonly UserManager<UserEntity> _userManager = userManager;
    private readonly SignInManager<UserEntity> _signInManager = signInManager;
    private readonly IAuthenticationSchemeProvider _authenticationSchemes = authenticationSchemes;

    // **************************************************************************************************************************
    [HttpGet("/auth/sign-in")]
    public IActionResult SignIn(string? returnUrl = null)
    {
        if (User.Identity?.IsAuthenticated == true)
            return Redirect("/events");

        ViewBag.ReturnUrl = returnUrl ?? "/index";
        return View(new SignInViewModel());
    }

    // **************************************************************************************************************************
    [HttpPost("/auth/sign-in")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignIn(SignInViewModel model, string? returnUrl = null)
    {
        ViewBag.ReturnUrl = returnUrl ?? "/index";

        if (!ModelState.IsValid)
            return View(model);

        var signInFormData = model.MapTo<SignInFormData>();

        var result = await _authService.SignInAsync(signInFormData);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Sign in failed.");
            return View(model);
        }

        return RedirectToLocal(returnUrl);
    }

    // **************************************************************************************************************************
    [HttpGet("/auth/sign-up")]
    public IActionResult SignUp()
    {
        return View(new SignUpViewModel());
    }

    // **************************************************************************************************************************
    [HttpPost("/auth/sign-up")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SignUp(SignUpViewModel model)
    {
        if (!ModelState.IsValid)
            return View(model);

        var signUpFormData = model.MapTo<SignUpFormData>();

        var result = await _authService.SignUpAsync(signUpFormData);
        if (!result.Succeeded)
        {
            ModelState.AddModelError(string.Empty, result.ErrorMessage ?? "Sign up failed.");
            return View(model);
        }

        return Redirect("/index");
    }

    // **************************************************************************************************************************
    [HttpPost("/auth/logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        await _authService.SignOutAsync();
        return Redirect("/auth/sign-in");
    }

    // *************************************************************************************************
    // Redirects the user to Google
    [HttpPost("/auth/external-login")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ExternalLogin(string? provider, string? returnUrl = null)
    {
        if (provider != GoogleDefaults.AuthenticationScheme ||
            await _authenticationSchemes.GetSchemeAsync(provider) == null)
        {
            return ExternalSignInError("Google sign-in is unavailable. You can still sign in with email and password.", returnUrl);
        }

        var redirectUrl = Url.Action(nameof(ExternalSignInCallback), "Auth", new { returnUrl });
        var properties = _signInManager.ConfigureExternalAuthenticationProperties(provider, redirectUrl);
        return Challenge(properties, provider);
    }

    // *************************************************************************************************
    [HttpGet("/auth/external-sign-in-callback")]
    public async Task<IActionResult> ExternalSignInCallback(string? returnUrl = null, string? remoteError = null)
    {
        if (!string.IsNullOrEmpty(remoteError))
            return ExternalSignInError("Google sign-in did not complete. Please try again.", returnUrl);

        var info = await _signInManager.GetExternalLoginInfoAsync();
        if (info == null)
            return ExternalSignInError("Your Google sign-in session could not be found. Please try again.", returnUrl);

        var signInResult = await _signInManager.ExternalLoginSignInAsync(
            info.LoginProvider,
            info.ProviderKey,
            isPersistent: false,
            bypassTwoFactor: true);

        if (signInResult.Succeeded)
        {
            await ApplyGoogleProfilePictureAsync(info);
            return RedirectToLocal(returnUrl);
        }

        if (signInResult.IsLockedOut || signInResult.IsNotAllowed || signInResult.RequiresTwoFactor)
            return ExternalSignInError("This account cannot sign in with Google right now.", returnUrl);

        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrWhiteSpace(email))
            return ExternalSignInError("Google did not provide an email address for this account.", returnUrl);

        var user = await _userManager.FindByEmailAsync(email);
        if (user == null)
        {
            var displayName = info.Principal.FindFirstValue(ClaimTypes.Name) ?? "Google User";
            user = new UserEntity { UserName = email, Email = email, DisplayName = displayName };

            var identityResult = await _userManager.CreateAsync(user);
            if (!identityResult.Succeeded)
            {
                foreach (var error in identityResult.Errors)
                    ModelState.AddModelError(string.Empty, error.Description);

                return ExternalSignInError("Could not create your account from Google.", returnUrl);
            }
        }

        var linkResult = await _userManager.AddLoginAsync(user, info);
        if (!linkResult.Succeeded)
        {
            foreach (var error in linkResult.Errors)
                ModelState.AddModelError(string.Empty, error.Description);

            return ExternalSignInError("Could not link your Google account.", returnUrl);
        }

        // Linking does not issue a cookie. Sign in through Identity even when Google supplies no picture.
        signInResult = await _signInManager.ExternalLoginSignInAsync(
            info.LoginProvider, info.ProviderKey, isPersistent: false, bypassTwoFactor: true);
        if (!signInResult.Succeeded)
            return ExternalSignInError("This account cannot sign in with Google right now.", returnUrl);

        await ApplyGoogleProfilePictureAsync(info, user);
        return RedirectToLocal(returnUrl);
    }

    // **************************************************************************************************************************
    private IActionResult ExternalSignInError(string message, string? returnUrl)
    {
        ModelState.AddModelError(string.Empty, message);
        ViewBag.ReturnUrl = returnUrl ?? "/index";
        return View("Signin", new SignInViewModel());
    }

    // **************************************************************************************************************************
    private async Task ApplyGoogleProfilePictureAsync(ExternalLoginInfo info, UserEntity? user = null)
    {
        var picture = info.Principal.FindFirstValue("picture");
        if (string.IsNullOrWhiteSpace(picture))
            return;

        user ??= await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);
        if (user == null)
            return;

        await _signInManager.SignInWithClaimsAsync(
            user,
            new AuthenticationProperties { IsPersistent = false },
            [new Claim(ClaimTypes.AuthenticationMethod, info.LoginProvider), new Claim("image", picture)]);
    }

    // **************************************************************************************************************************
    private IActionResult RedirectToLocal(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl) || returnUrl is "~/" or "/")
            return Redirect("/events");

        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : Redirect("/events");
    }
}
