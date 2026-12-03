using Microsoft.Extensions.Options;
using Atrium.Id;
using Atrium.Results;

namespace Atrium.Identity;

/// <summary>A redeemed or issued refresh token.</summary>
/// <param name="UserId">Owner of the token.</param>
/// <param name="Token">Opaque value to return to the client; only its digest is stored.</param>
/// <param name="FamilyId">Rotation lineage, shared by every token in one chain.</param>
/// <param name="ExpiresAtUtc">Absolute expiry.</param>
public readonly record struct AtriumRefreshTokenTicket(
    long UserId,
    string Token,
    string FamilyId,
    DateTime ExpiresAtUtc);
