using System.Security.Claims;
using Hogsmeade.Server.Modules.Auth;

namespace Hogsmeade.Server.Modules.Profile;

public static class PlayerProfileModule
{
    public static IServiceCollection AddPlayerProfileModule(this IServiceCollection services)
    {
        services.AddSingleton<IPlayerProfileService, PlayerProfileService>();
        return services;
    }

    public static IEndpointRouteBuilder MapPlayerProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/account/profile").RequireAuthorization();

        group.MapGet("/", async (
            ClaimsPrincipal user,
            IPlayerProfileService profiles,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetAccountId(user, out var accountId)) return Results.Unauthorized();
            var profile = await profiles.GetAsync(accountId, cancellationToken);
            return profile is null ? Results.NotFound() : Results.Ok(profile);
        });

        group.MapPut("/", async (
            HttpContext context,
            ClaimsPrincipal user,
            SaveProfileRequest request,
            IPlayerProfileService profiles,
            CancellationToken cancellationToken) =>
        {
            if (!TryGetAccountId(user, out var accountId)) return Results.Unauthorized();
            var result = await profiles.SaveAsync(
                accountId,
                request.DisplayName,
                request.Gender,
                request.Faculty,
                cancellationToken);
            if (result.Status == PlayerProfileSaveStatus.Success && result.Profile is not null)
            {
                await AuthModule.RefreshSessionDisplayNameAsync(context, accountId, result.Profile.DisplayName);
                return Results.Ok(new { success = true, profile = result.Profile });
            }

            var (status, error) = result.Status switch
            {
                PlayerProfileSaveStatus.NotFound => (StatusCodes.Status404NotFound, "profile_not_found"),
                PlayerProfileSaveStatus.FacultyConflict => (StatusCodes.Status409Conflict, "faculty_immutable"),
                PlayerProfileSaveStatus.InvalidGender => (StatusCodes.Status400BadRequest, "invalid_gender"),
                PlayerProfileSaveStatus.InvalidFaculty => (StatusCodes.Status400BadRequest, "invalid_faculty"),
                _ => (StatusCodes.Status400BadRequest, "invalid_nickname"),
            };
            return Results.Json(new { success = false, error, message = result.Message }, statusCode: status);
        });

        return endpoints;
    }

    private static bool TryGetAccountId(ClaimsPrincipal user, out Guid accountId) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out accountId);

    public sealed record SaveProfileRequest(string? DisplayName, string? Gender, string? Faculty);
}
