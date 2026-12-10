using System.Text.RegularExpressions;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Infrastructure.Local;

namespace ProcessEngine.Api.Endpoints;

internal static class UserEndpoints
{
    private static readonly Regex IdPattern = new(@"\A[a-z][a-z0-9_-]{0,62}\z", RegexOptions.CultureInvariant);

    public static void MapUsers(this RouteGroupBuilder api)
    {
        api.MapGet("/users", (DemoUserDirectory directory) => directory.List());
        api.MapGet("/roles", (DemoUserDirectory directory) => directory.ListRoles());

        api.MapPost("/users", (CreateUser request, HttpContext context, DemoUserDirectory directory) =>
        {
            var actor = RequireUserManagement(context, directory);
            ValidateIdentity(request.Id, request.Name);
            var role = request.Role is { } roleId ? directory.FindRole(roleId) : null;
            if (request.Id == "system" || role is null)
                throw ProcessProblem.BadRequest();

            RequireGrant(actor, role.Permissions);
            var user = new DemoUser(request.Id!, request.Name!.Trim(), role.Id);
            if (!directory.TryAdd(user))
                throw new ProcessProblem(409, "user_exists", "This user ID is already registered.");
            return Results.Json(user, statusCode: 201);
        });

        api.MapDelete("/users/{id}", ([Microsoft.AspNetCore.Mvc.FromServices] IProcessStore store, string id, HttpContext context, DemoUserDirectory directory) =>
        {
            var actor = RequireUserManagement(context, directory);
            if (DemoUserDirectory.IsBuiltInUser(id) || id == ApiContracts.Actor(context))
                throw new ProcessProblem(409, "user_protected", "A built-in or current user cannot be deleted.");

            var user = directory.Find(id);
            if (user is null)
                return Results.NoContent();

            var role = directory.FindRole(user.Role) ?? throw ProcessProblem.Unavailable();
            RequireGrant(actor, role.Permissions);
            return directory.RemoveUser(user) switch
            {
                UserRemoval.InUse => throw new ProcessProblem(409, "user_in_use", "The user is assigned to an open task or a process definition still in use."),
                UserRemoval.NotFound => throw new ProcessProblem(409, "user_conflict", "The user or their role changed. Refresh and retry."),
                _ => Results.NoContent()
            };
        });

        api.MapPatch("/users/{id}/role", (string id, ChangeUserRole request, HttpContext context, DemoUserDirectory directory) =>
        {
            var actor = RequireUserManagement(context, directory);
            var user = directory.Find(id) ?? throw ProcessProblem.NotFound();
            if (DemoUserDirectory.IsBuiltInUser(id))
                throw new ProcessProblem(409, "user_builtin", "The role of a built-in demo user cannot be changed.");

            var currentRole = directory.FindRole(user.Role) ?? throw ProcessProblem.Unavailable();
            var newRole = request.Role is { } roleId ? directory.FindRole(roleId) : null;
            if (newRole is null)
                throw ProcessProblem.BadRequest();

            RequireGrant(actor, currentRole.Permissions.Concat(newRole.Permissions));
            if (!directory.TryChangeRole(user, newRole.Id))
                throw new ProcessProblem(409, "user_role_conflict", "The user or role changed. Refresh and retry.");
            return Results.Ok(user with { Role = newRole.Id });
        });

        api.MapDelete("/roles/{id}", (string id, HttpContext context, DemoUserDirectory directory) =>
        {
            var actor = RequireUserManagement(context, directory);
            var role = directory.FindRole(id);
            if (role is null)
                return Results.NoContent();

            RequireGrant(actor, role.Permissions);
            return directory.RemoveRole(id) switch
            {
                RoleRemoval.BuiltIn => throw new ProcessProblem(409, "role_builtin", "Built-in roles cannot be deleted."),
                RoleRemoval.InUse => throw new ProcessProblem(409, "role_in_use", "This role is still assigned to users."),
                _ => Results.NoContent()
            };
        });

        api.MapPost("/roles", (CreateRole request, HttpContext context, DemoUserDirectory directory) =>
        {
            var actor = RequireUserManagement(context, directory);
            ValidateIdentity(request.Id, request.Name);
            if (request.Permissions is null || request.Permissions.Any(permission =>
                permission is null || !ProcessPermissions.IsKnown(permission)))
                throw ProcessProblem.BadRequest();

            var permissions = request.Permissions.Distinct(StringComparer.Ordinal).ToArray();
            RequireGrant(actor, permissions);
            var role = new ProcessRole(request.Id!, request.Name!.Trim(), permissions);
            if (!directory.TryAddRole(role))
                throw new ProcessProblem(409, "role_exists", "This role ID is already registered.");
            return Results.Json(role, statusCode: 201);
        });
    }

    private static ProcessRole RequireUserManagement(HttpContext context, DemoUserDirectory directory)
    {
        if (directory.Find(ApiContracts.Actor(context)) is not { } user ||
            directory.FindRole(user.Role) is not { } role ||
            !role.Permissions.Contains(ProcessPermissions.ManageUsers, StringComparer.Ordinal))
            throw ProcessProblem.Forbidden();
        return role;
    }

    private static void RequireGrant(ProcessRole actor, IEnumerable<string> permissions)
    {
        if (permissions.Except(actor.Permissions, StringComparer.Ordinal).Any())
            throw ProcessProblem.Forbidden();
    }

    private static void ValidateIdentity(string? id, string? name)
    {
        if (id is null || !IdPattern.IsMatch(id) || name?.Trim() is not { Length: > 0 and <= 100 })
            throw ProcessProblem.BadRequest();
    }

    private sealed record ChangeUserRole(string? Role);
    private sealed record CreateUser(string? Id, string? Name, string? Role);
    private sealed record CreateRole(string? Id, string? Name, string[]? Permissions);
}
