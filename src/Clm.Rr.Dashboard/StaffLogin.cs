using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace Clm.Rr.Dashboard;

public static class StaffLogin
{
    public static Task SignInAsync(HttpContext context, StaffIdentity account)
    {
        var claims = new[]
        {
            new Claim(ClaimTypes.Name, account.Username),
            new Claim(ClaimTypes.Role, account.Role),
            new Claim("security_stamp", account.SecurityStamp),
            new Claim("change_required", account.ChangeRequired ? "true" : "false")
        };
        var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
        return context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
            new ClaimsPrincipal(identity));
    }
}
