using System.Security.Cryptography;
using Lembos.Core.Authorization;
using Lembos.Identity.Server.Infrastructure.Data;
using Lembos.Identity.Server.Infrastructure.Identity;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using OpenIddict.Abstractions;

namespace Lembos.Identity.Server.Endpoints;

internal static partial class AdminEndpoints
{
    /// <summary>A public key the machine signs its assertions with, as a SubjectPublicKeyInfo PEM.</summary>
    internal sealed record SyncedKey(string KeyId, string PublicKey);

    /// <param name="Status"><c>Active</c> or <c>Archived</c>, as the Orchestrator holds it.</param>
    /// <param name="Keys">The whole key set, replacing what is registered.</param>
    internal sealed record SyncServiceAccountRequest(
        string ClientId,
        string DisplayName,
        string Status,
        bool RequiresDelegation,
        IReadOnlyList<RoleDescriptor> Roles,
        IReadOnlyList<SyncedKey> Keys);

    /// <param name="Created">False when the account already existed: a redelivery, or a later change.</param>
    internal sealed record SyncServiceAccountResponse(Guid Id, bool Created);

    /// <summary>
    /// Makes a team's machine exist here as the Orchestrator holds it: the account under its id, the roles it holds,
    /// whether it may act, and the OAuth client that authenticates as it with the keys it sends.
    /// </summary>
    /// <remarks>
    /// Only for machines the Orchestrator created: the seeder reconciles a declared account's client from
    /// configuration, and would overwrite a key set written here on the next start.
    /// <para>
    /// Idempotent by id, not client id, because the id is what the token's subject names on both sides (ADR007). The
    /// key set arrives whole on every sync and the registration is made to match it.
    /// </para>
    /// <para>
    /// Archiving revokes the tokens the machine already holds, as a person's archiving does.
    /// </para>
    /// </remarks>
    internal static async Task<IResult> SyncServiceAccountAsync(
        Guid id,
        [FromBody] SyncServiceAccountRequest request,
        [FromServices] UserManager<ApplicationUser> userManager,
        [FromServices] RoleManager<IdentityRole<Guid>> roleManager,
        [FromServices] IOpenIddictApplicationManager applications,
        [FromServices] IOpenIddictTokenManager tokens,
        [FromServices] ApplicationDbContext context,
        [FromServices] ILogger<ApplicationUser> logger,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ClientId) || string.IsNullOrWhiteSpace(request.DisplayName))
            return Results.BadRequest("A client id and a display name are required.");

        if (BuiltInServiceAccounts.ForClient(request.ClientId) is not null || BuiltInServiceAccounts.Declares(id))
        {
            return Results.Problem(
                $"'{request.ClientId}' is declared by the platform and reconciled from configuration; it is not "
                + "managed through this endpoint.",
                statusCode: StatusCodes.Status409Conflict);
        }

        var archived = string.Equals(request.Status, "Archived", StringComparison.OrdinalIgnoreCase);

        if (request.Keys.Count == 0 && !archived)
        {
            // The Orchestrator refuses to leave an active key account with no key, so reaching here means the
            // two disagree — and a client registered with an empty key set could authenticate with nothing,
            // which is better said than silently registered.
            return Results.Problem("A key account in service needs at least one public key.",
                statusCode: StatusCodes.Status409Conflict);
        }

        // Roles before the account, for the reason the person's route gives: nobody is put into a role that
        // does not exist yet. A team's machine holds what a person could, so a machine-only role is refused
        // here as it is there — the Orchestrator refuses it first, and reaching here means the two disagree.
        var (wanted, refused) = await ApplyRolesAsync(
            id, request.Roles, roleManager, context, machineOnlyHolder: "the platform's own service accounts");

        if (refused is not null)
            return refused;

        var created = false;

        if (await userManager.FindByIdAsync(id.ToString()) is null)
        {
            // By client id as well, because the client id is unique and the account's id is what the
            // Orchestrator minted: two accounts claiming one client would make the token endpoint's lookup
            // ambiguous, and a 409 here is better than a 500 there.
            if (userManager.Users.Any(user => user.ClientId == request.ClientId))
            {
                return Results.Problem(
                    $"Another account already authenticates as '{request.ClientId}'.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            var account = new ApplicationUser
            {
                Id = id,
                // Prefixed, and never an address, for the reason the seeder gives: nothing that looks up a
                // person by name or email may reach a machine.
                UserName = $"svc-{request.ClientId}",
                DisplayName = request.DisplayName,
                Email = null,
                EmailConfirmed = false,
                Status = archived ? UserStatus.Disabled : UserStatus.Active,
                Type = AccountType.Service,
                ClientId = request.ClientId,
                RequiresDelegation = request.RequiresDelegation
            };

            var creation = await userManager.CreateAsync(account);
            if (!creation.Succeeded)
                return Conflict(id, creation, "create the service account");

            created = true;
            logger.LogInformation("Created service account {AccountId} for client {ClientId}.", id, request.ClientId);
        }

        var synced = await WithAccountAsync(id, userManager, context, async account =>
        {
            // A person's id arriving on the machine route is a defect on the Orchestrator's side, and
            // overwriting them as a machine would be the worst way to discover it.
            if (account.Type is not AccountType.Service)
            {
                return Results.Problem("This account belongs to a person.",
                    statusCode: StatusCodes.Status409Conflict);
            }

            account.DisplayName = request.DisplayName;
            account.RequiresDelegation = request.RequiresDelegation;
            account.Status = archived ? UserStatus.Disabled : UserStatus.Active;

            var updated = await userManager.UpdateAsync(account);
            if (!updated.Succeeded)
                return Conflict(id, updated, "synchronize");

            return await HoldExactlyAsync(account, wanted, concurrencyToken: null, userManager, logger);
        });

        if (synced is not NoContent)
            return synced;

        // The client, last: a registered client whose account was never written could obtain a token the
        // Orchestrator knows nothing about, where an account without a client can obtain nothing.
        OpenIddictApplicationDescriptor descriptor;

        try
        {
            descriptor = DescriptorFor(request);
        }
        catch (CryptographicException error)
        {
            return Results.Problem($"A public key could not be read: {error.Message}",
                statusCode: StatusCodes.Status409Conflict);
        }

        var existing = await applications.FindByClientIdAsync(request.ClientId, cancellationToken);

        if (existing is null)
        {
            await applications.CreateAsync(descriptor, cancellationToken);
            logger.LogInformation("Registered client {ClientId} for service account {AccountId} with {KeyCount} key(s).",
                request.ClientId, id, request.Keys.Count);
        }
        else
        {
            await applications.UpdateAsync(existing, descriptor, cancellationToken);
            logger.LogInformation("Client {ClientId} now verifies {KeyCount} key(s).", request.ClientId, request.Keys.Count);
        }

        if (archived)
        {
            var revoked = 0;

            await foreach (var token in tokens.FindBySubjectAsync(id.ToString(), cancellationToken))
            {
                if (await tokens.TryRevokeAsync(token, cancellationToken))
                    revoked++;
            }

            logger.LogInformation("Archived service account {AccountId}; revoked {TokenCount} token(s).", id, revoked);
        }

        return Results.Ok(new SyncServiceAccountResponse(id, created));
    }

    /// <summary>
    /// The client a team's machine authenticates as: confidential, with a key set and no secret, and the one grant that
    /// lets a machine act on its own authority.
    /// </summary>
    /// <remarks>
    /// Never token exchange: a team's machine is not offered delegation, so the account's <c>RequiresDelegation</c> has
    /// no grant to use. The key ids are the Orchestrator's, so an assertion's <c>kid</c> names the same key on both
    /// sides.
    /// </remarks>
    private static OpenIddictApplicationDescriptor DescriptorFor(SyncServiceAccountRequest request)
    {
        var descriptor = new OpenIddictApplicationDescriptor
        {
            ClientId = request.ClientId,
            DisplayName = request.DisplayName,
            ApplicationType = OpenIddictConstants.ApplicationTypes.Native,
            ClientType = OpenIddictConstants.ClientTypes.Confidential,
            ConsentType = OpenIddictConstants.ConsentTypes.Implicit,
            JsonWebKeySet = ClientKeySets.Of(request.Keys.Select(key => ((string?)key.KeyId, key.PublicKey)))
        };

        descriptor.Permissions.Add(OpenIddictConstants.Permissions.GrantTypes.ClientCredentials);
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.Endpoints.Token);
        descriptor.Permissions.Add(OpenIddictConstants.Permissions.Prefixes.Scope + "platform");

        return descriptor;
    }
}
