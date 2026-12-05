using Microsoft.AspNetCore.Builder;

namespace Atrium.AspNetCore.Crypto;

/// <summary>
/// Adds payload protection whenever a key provider is registered.
/// </summary>
/// <remarks>
/// A key provider is the one thing only this package's host can supply, so its presence is the opt-in.
/// Decryption runs before idempotency on purpose: the request fingerprint must be taken over what the
/// endpoint will actually see, not over ciphertext that differs for every attempt.
/// </remarks>
public sealed class PayloadProtectionPipelineContributor : IAtriumPipelineContributor
{
    /// <inheritdoc />
    public int Order => AtriumPipelineOrder.PayloadProtection;

    /// <inheritdoc />
    public void Configure(AtriumPipelineContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.IsEnabled(context.Options.UsePayloadProtection, typeof(IAtriumPayloadKeyProvider)))
        {
            context.Application.UseAtriumPayloadProtection();
        }
    }
}
