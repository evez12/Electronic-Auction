using System.Security.Claims;
using AuctionApi.Domain;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AuctionApi.Security;

public static class Policies
{
    public const string AdminOnly = "AdminOnly";
    public const string AuctionOwnerOrAdmin = "AuctionOwnerOrAdmin";
}

public static class ClaimsExtensions
{
    public static Guid GetUserId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirst("sub")?.Value, out var id) ? id : Guid.Empty;

    public static string GetUserName(this ClaimsPrincipal user) =>
        user.FindFirst("name")?.Value ?? string.Empty;
}

/// <summary>Resource-based authorization: only the auction owner or an administrator may close it.</summary>
public sealed class AuctionOwnerOrAdminRequirement : IAuthorizationRequirement { }

public sealed class AuctionOwnerOrAdminHandler : AuthorizationHandler<AuctionOwnerOrAdminRequirement, Auction>
{
    protected override Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AuctionOwnerOrAdminRequirement requirement,
        Auction resource)
    {
        var userId = context.User.GetUserId();
        var isOwner = userId != Guid.Empty && userId == resource.SellerId;

        if (isOwner || context.User.IsInRole(Roles.Admin))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Intentionally vulnerable lab endpoints exist only when Lab:EnableVulnerableEndpoints is true
/// (Development by default). In every other environment they answer 404.
/// </summary>
public sealed class LabEndpointAttribute : ActionFilterAttribute
{
    public override void OnActionExecuting(ActionExecutingContext context)
    {
        var cfg = context.HttpContext.RequestServices.GetRequiredService<IConfiguration>();
        if (!cfg.GetValue("Lab:EnableVulnerableEndpoints", false))
        {
            context.Result = new NotFoundResult();
        }
    }
}
