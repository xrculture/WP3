using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using XRCulture3DReconstruction.Services;

namespace XRCulture3DReconstruction.Pages.Account
{
    [AllowAnonymous]
    public class LoginModel : PageModel
    {
        public const string AuthenticationScheme = "XRCulture3DReconstructionCookieAuth";
        private static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(14);

        private readonly ILogger<LoginModel> _logger;
        private readonly AccountStore _accounts;

        public LoginModel(ILogger<LoginModel> logger, AccountStore accounts)
        {
            _logger = logger;
            _accounts = accounts;
        }

        [BindProperty]
        public LoginInputModel LoginInput { get; set; } = new();

        [BindProperty(SupportsGet = true)]
        public string? ReturnUrl { get; set; }

        public IActionResult OnGet()
        {
            // Already signed in
            if (User.Identity?.IsAuthenticated == true)
            {
                return LocalRedirect(GetSafeReturnUrl());
            }

            return Page();
        }

        public async Task<IActionResult> OnPostAsync()
        {
            if (!ModelState.IsValid)
            {
                return Page();
            }

            var account = _accounts.Validate(LoginInput.Username!, LoginInput.Password!);
            if (account is null)
            {
                _logger.LogWarning("Failed login attempt from {RemoteIp}", HttpContext.Connection.RemoteIpAddress);
                ModelState.AddModelError(string.Empty, "Invalid login attempt.");

                return Page();
            }

            // Use the name from the accounts file: it is also the user's models folder
            var claims = new[]
            {
                new Claim(ClaimTypes.Name, account.UserName),
                new Claim(ClaimTypes.Role, account.Role)
            };

            await HttpContext.SignInAsync(
                AuthenticationScheme,
                new ClaimsPrincipal(new ClaimsIdentity(claims, AuthenticationScheme)),
                new AuthenticationProperties
                {
                    IsPersistent = LoginInput.RememberMe,
                    ExpiresUtc = DateTimeOffset.UtcNow.Add(SessionLifetime)
                });

            _logger.LogInformation("User {UserName} ({Role}) logged in.", account.UserName, account.Role);

            return LocalRedirect(GetSafeReturnUrl());
        }

        /// <summary>Only local URLs are allowed, to prevent open redirects.</summary>
        private string GetSafeReturnUrl() =>
            Url.IsLocalUrl(ReturnUrl) ? ReturnUrl! : Url.Content("~/");
    }

    public class LoginInputModel
    {
        [Required]
        public string? Username { get; set; }

        [Required]
        [DataType(DataType.Password)]
        public string? Password { get; set; }

        [Display(Name = "Remember me")]
        public bool RememberMe { get; set; }
    }
}