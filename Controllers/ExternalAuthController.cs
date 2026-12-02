using System.Security.Claims;
using Agroskalka.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace Agroskalka.Controllers;

[Route("auth")]
public class ExternalAuthController : Controller
{
    private readonly SignInManager<User> _signInManager;
    private readonly UserManager<User> _userManager;
    private readonly ILogger<ExternalAuthController> _logger;

    public ExternalAuthController(
        SignInManager<User> signInManager, 
        UserManager<User> userManager,
        ILogger<ExternalAuthController> logger)
    {
        _signInManager = signInManager;
        _userManager = userManager;
        _logger = logger;
    }

    [HttpGet("keycloak-login")]
    public IActionResult KeycloakLogin(string? returnUrl = "/")
    {
        // 1. Walidacja adresu powrotnego już na wejściu
        var safeReturnUrl = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) 
            ? returnUrl 
            : "/";

        var redirectUrl = Url.Action(nameof(KeycloakCallback), "ExternalAuth", new { returnUrl = safeReturnUrl });
        var properties = _signInManager.ConfigureExternalAuthenticationProperties("Keycloak", redirectUrl);
        return Challenge(properties, "Keycloak");
    }

    [HttpGet("keycloak-callback")]
    public async Task<IActionResult> KeycloakCallback(string? returnUrl = "/")
    {
        var info = await _signInManager.GetExternalLoginInfoAsync();
        if (info == null)
        {
            return Redirect("/Identity/Account/Login");
        }

        var email = info.Principal.FindFirstValue(ClaimTypes.Email);
        if (string.IsNullOrEmpty(email))
        {
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            TempData["ErrorMessage"] = "Dostawca Keycloak nie przekazał adresu e-mail.";
            return Redirect("/Identity/Account/Login");
        }

        // 2. Bezwzględna weryfikacja e-maila PRZED migracją lub założeniem nowego konta
        var isEmailVerified = string.Equals(
            info.Principal.FindFirstValue("email_verified"),
            "true",
            StringComparison.OrdinalIgnoreCase);

        if (!isEmailVerified)
        {
            await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
            TempData["ErrorMessage"] = "Potwierdź swój adres e-mail w Keycloak przed zalogowaniem.";
            return Redirect("/Identity/Account/Login");
        }

        // 3. Sprawdzamy istniejące powiązanie OIDC
        var user = await _userManager.FindByLoginAsync(info.LoginProvider, info.ProviderKey);

        if (user == null)
        {
            // Sprawdzamy, czy w bazie istnieje konto lokalne z tym e-mailem
            var existingUser = await _userManager.FindByEmailAsync(email);

            if (existingUser != null)
            {
                // Migracja konta lokalnego
                var addLoginResult = await _userManager.AddLoginAsync(existingUser, info);
                if (!addLoginResult.Succeeded)
                {
                    _logger.LogWarning("Błąd łączenia konta dla {Email}: {Errors}", email, string.Join(", ", addLoginResult.Errors.Select(e => e.Description)));
                    await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                    TempData["ErrorMessage"] = "Nie udało się połączyć konta z Keycloak.";
                    return Redirect("/Identity/Account/Login");
                }

                // Usuwamy lokalne hasło i dane
                if (await _userManager.HasPasswordAsync(existingUser))
                {
                    await _userManager.RemovePasswordAsync(existingUser);
                }

                existingUser.Name = null;
                existingUser.Surname = null;

                // Wyłączamy lokalne 2FA
                if (await _userManager.GetTwoFactorEnabledAsync(existingUser))
                {
                    await _userManager.SetTwoFactorEnabledAsync(existingUser, false);
                }

                const string internalLoginProvider = "[AspNetUserStore]";
                await _userManager.RemoveAuthenticationTokenAsync(existingUser, internalLoginProvider, "AuthenticatorKey");
                await _userManager.RemoveAuthenticationTokenAsync(existingUser, internalLoginProvider, "RecoveryCodes");

                await _signInManager.ForgetTwoFactorClientAsync();

                if (!existingUser.EmailConfirmed)
                {
                    existingUser.EmailConfirmed = true;
                }

                await _userManager.UpdateAsync(existingUser);
                user = existingUser;
            }
            else
            {
                // Zupełnie nowy użytkownik — zakładamy konto ze statusem potwierdzonego e-maila
                user = new User
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true,
                    Name = null,
                    Surname = null,
                    IsActive = true,
                    IsApproved = true
                };

                var createResult = await _userManager.CreateAsync(user);
                if (!createResult.Succeeded)
                {
                    _logger.LogError("Błąd tworzenia użytkownika {Email}: {Errors}", email, string.Join(", ", createResult.Errors.Select(e => e.Description)));
                    await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                    TempData["ErrorMessage"] = "Nie udało się utworzyć konta użytkownika.";
                    return Redirect("/Identity/Account/Login");
                }

                var addLoginResult = await _userManager.AddLoginAsync(user, info);
                if (!addLoginResult.Succeeded)
                {
                    _logger.LogError("Błąd podpinania loginu Keycloak dla {Email}: {Errors}", email, string.Join(", ", addLoginResult.Errors.Select(e => e.Description)));
                    await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);
                    TempData["ErrorMessage"] = "Nie udało się dokończyć rejestracji konta.";
                    return Redirect("/Identity/Account/Login");
                }
            }
        }

        // 4. Dwukierunkowa synchronizacja ról z Keycloaka (dodawanie i odbieranie uprawnień)
        var kcRoles = info.Principal.FindAll("roles").Select(c => c.Value)
            .Concat(info.Principal.FindAll(ClaimTypes.Role).Select(c => c.Value))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (kcRoles.Contains("Admin"))
        {
            if (!await _userManager.IsInRoleAsync(user, "Admin"))
                await _userManager.AddToRoleAsync(user, "Admin");

            if (await _userManager.IsInRoleAsync(user, "Client"))
                await _userManager.RemoveFromRoleAsync(user, "Client");
        }
        else
        {
            // Jeśli użytkownik utracił rolę Admin w Keycloak, odbieramy ją również lokalnie
            if (await _userManager.IsInRoleAsync(user, "Admin"))
                await _userManager.RemoveFromRoleAsync(user, "Admin");

            if (!await _userManager.IsInRoleAsync(user, "Client"))
                await _userManager.AddToRoleAsync(user, "Client");
        }

        // 5. Logowanie w lokalnej sesji i zachowanie id_token do wylogowania
        var authProps = new AuthenticationProperties { IsPersistent = false };
        var idToken = info.AuthenticationTokens?.FirstOrDefault(t => t.Name == "id_token")?.Value;
        if (!string.IsNullOrEmpty(idToken))
        {
            authProps.StoreTokens(new[]
            {
                new AuthenticationToken { Name = "id_token", Value = idToken }
            });
        }

        var extraClaims = new List<Claim>();
        var givenName = info.Principal.FindFirstValue(ClaimTypes.GivenName);
        var surname = info.Principal.FindFirstValue(ClaimTypes.Surname);

        if (!string.IsNullOrWhiteSpace(givenName))
            extraClaims.Add(new Claim(ClaimTypes.GivenName, givenName));

        if (!string.IsNullOrWhiteSpace(surname))
            extraClaims.Add(new Claim(ClaimTypes.Surname, surname));

        await _signInManager.SignInWithClaimsAsync(user, authProps, extraClaims);
        await HttpContext.SignOutAsync(IdentityConstants.ExternalScheme);

        var safeRedirect = !string.IsNullOrEmpty(returnUrl) && Url.IsLocalUrl(returnUrl) 
            ? returnUrl 
            : "/";

        return LocalRedirect(safeRedirect);
    }

    [HttpPost("logout")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Logout()
    {
        var idToken = await HttpContext.GetTokenAsync("id_token");

        await _signInManager.SignOutAsync();

        if (!string.IsNullOrEmpty(idToken))
        {
            var props = new AuthenticationProperties { RedirectUri = "/" };
            props.StoreTokens(new[]
            {
                new AuthenticationToken { Name = "id_token", Value = idToken }
            });

            return SignOut(props, "Keycloak");
        }

        return Redirect("/");
    }
}