using Microsoft.AspNetCore.Authorization;
using StyleStore.Identity.Auth;
using StyleStore.Web;

namespace StyleStore.Identity.Admin;

/// <summary>Grants a <see cref="PermissionRequirement"/> when the signed-in admin's role holds that permission.</summary>
public sealed class PermissionHandler : AuthorizationHandler<PermissionRequirement>
{
    protected override Task HandleRequirementAsync(AuthorizationHandlerContext context, PermissionRequirement requirement)
    {
        if (AdminSessionHandler.RoleOf(context.User) is { } role && AdminPermissions.Has(role, requirement.Permission))
        {
            context.Succeed(requirement);
        }

        return Task.CompletedTask;
    }
}
