using System.ComponentModel;
using System.Security.Claims;
using System.Text.Json;
using GuardianEye.Core.Tools;
using GuardianEye.Lens.Pets.Services;
using ModelContextProtocol.Server;

namespace GuardianEye.Gateway;

/// <summary>Creates and revokes guest care links for the configured household owner.</summary>
/// <param name="shares">The Pets Lens share service.</param>
/// <param name="options">The gateway owner login and public origin.</param>
/// <param name="http">The authenticated request context.</param>
[McpServerToolType]
public sealed class PetCareShareTools(
    PetCareShares shares,
    GatewayOptions options,
    IHttpContextAccessor http
)
{
    private const string CreateTool = "create_pet_care_share";
    private const string RevokeTool = "revoke_pet_care_share";

    internal static bool IsManagementTool(string tool) => tool is CreateTool or RevokeTool;

    internal static bool Available(GatewayOptions config, ClaimsPrincipal? user, string tool)
    {
        if (!IsManagementTool(tool))
            return true;
        return user?.Identity?.IsAuthenticated == true
            && GatewayPolicy.AccessOf(user) == "write"
            && !string.IsNullOrWhiteSpace(config.PetCareShareOwner)
            && config.PetCareShareOwner
                == $"{user.FindFirstValue("iss")}|{user.FindFirstValue("sub")}";
    }

    /// <summary>Issues a one-time link response for the explicitly selected pets and lifetime.</summary>
    /// <param name="pets">The pet display names selected by the owner.</param>
    /// <param name="hours">How long the recipient may access the share, from one to 168 hours.</param>
    /// <returns>The link, share identifier and expiration.</returns>
    [
        McpServerTool(Name = CreateTool),
        Description(
            "Create a private, read-only care link for selected pets. Confirm the exact pets from list_pets and the expiry in hours with the owner first. Give the link to the owner privately; they can send it to the sitter. Keep the share ID for revocation."
        )
    ]
    public Task<string> CreateAsync(string[] pets, int hours) =>
        ToolErrors.RunAsync(CreateTool, async () =>
        {
            RequireOwner(CreateTool);
            if (
                !Uri.TryCreate(options.PublicUrl, UriKind.Absolute, out var origin)
                || origin.Scheme != "https"
                || origin.UserInfo.Length > 0
                || origin.Query.Length > 0
                || origin.Fragment.Length > 0
                || origin.AbsolutePath != "/"
            )
                throw new ToolException(
                    "The gateway public URL is not an HTTPS origin. Set Gateway:PublicUrl to the public HTTPS base URL and retry."
                );
            var created = await shares.CreateAsync(options.PetCareShareOwner, pets, hours);
            return JsonSerializer.Serialize(
                new
                {
                    shareId = created.ShareId,
                    link = origin.GetLeftPart(UriPartial.Authority)
                        + "/pet-care#"
                        + created.Credential,
                    expiresAt = created.ExpiresAt,
                }
            );
        });

    /// <summary>Revokes a care link so subsequent requests can no longer use it.</summary>
    /// <param name="shareId">The non-secret ID from the create response.</param>
    /// <returns>The share ID and revocation time.</returns>
    [
        McpServerTool(Name = RevokeTool, Destructive = true),
        Description(
            "Revokes a pet care share by the share ID from create_pet_care_share. Confirm with the owner before revoking. The link stops working immediately for subsequent requests."
        )
    ]
    public Task<string> RevokeAsync(string shareId) => ToolErrors.RunAsync(RevokeTool, async () =>
        {
            RequireOwner(RevokeTool);
            if (!Guid.TryParse(shareId, out var id))
                throw new ToolException(
                    "The pet care share ID must be a GUID. Copy the share ID from the original creation response and retry."
                );
            var at = await shares.RevokeAsync(options.PetCareShareOwner, id);
            return JsonSerializer.Serialize(new { revoked = id, at });
        });

    private void RequireOwner(string tool)
    {
        if (!Available(options, http.HttpContext?.User, tool))
            throw new ToolException(
                "This login cannot manage pet care shares. Configure Gateway:PetCareShareOwner and sign in with that account's write access."
            );
    }
}
