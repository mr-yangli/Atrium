using System.Data;
using Atrium.Authorization;
using Atrium.AspNetCore.Http;
using Atrium.Uow;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Atrium.AspNetCore.HttpApi;

/// <summary>
/// Runs a generated application service endpoint inside a unit of work.
/// </summary>
/// <remarks>
/// <para>
/// This is what makes an application service transactional by convention. Without it, each save commits on
/// its own, so a use case that writes through two module contexts can leave the first behind when the second
/// fails, and the audit rows describing a change can commit without the change. With it, everything the
/// endpoint enlisted is saved together and committed once, after the method returned and before the
/// response is written.
/// </para>
/// <para>
/// Writes are transactional and reads are not unless configured otherwise
/// (<see cref="AtriumHttpApiOptions"/>), which mirrors how the design treats a query endpoint: it should not
/// hold a connection open for the length of a request just for uniformity. A method opts out or overrides
/// with <see cref="AtriumUnitOfWorkAttribute"/>.
/// </para>
/// <para>
/// A boundary the endpoint already has is joined, never duplicated. The idempotency middleware opens one
/// before the endpoint runs so the stored response and the business write commit together, and a scope
/// hosts a single unit of work; the filter then commits nothing and leaves that to the owner.
/// </para>
/// </remarks>
public sealed class AtriumUnitOfWorkEndpointFilter(
    IOptions<AtriumHttpApiOptions> options,
    ILogger<AtriumUnitOfWorkEndpointFilter> logger) : IEndpointFilter
{
    /// <summary>Invokes the endpoint inside a unit of work.</summary>
    public async ValueTask<object?> InvokeAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var httpContext = context.HttpContext;
        var services = httpContext.RequestServices;
        var manager = services.GetService<IAtriumUnitOfWorkManager>();
        var metadata = httpContext.GetEndpoint()?.Metadata.GetMetadata<AtriumUnitOfWorkAttribute>();
        var settings = options.Value;

        // No adapter means nothing to open. With the convention off, only a method that asked for a unit of
        // work explicitly gets one; a bare attribute is exactly that request.
        if (manager is null
            || metadata?.IsDisabled == true
            || (!settings.UnitOfWorkEnabled && metadata is null))
        {
            return await next(context).ConfigureAwait(false);
        }

        var cancellationToken = httpContext.RequestAborted;
        var ownsBoundary = manager.Current is null;

        // A boundary the endpoint already has is joined; opening the first one is what this filter owns.
        var unitOfWork = ownsBoundary
            ? await manager.BeginAsync(CreateOptions(metadata, settings, httpContext.Request.Method), cancellationToken)
                .ConfigureAwait(false)
            : manager.Current!;

        try
        {
            var result = await next(context).ConfigureAwait(false);
            if (ownsBoundary)
            {
                // Before the response is written: a failed commit must surface as an error envelope rather
                // than as a success body that describes data that never landed.
                await unitOfWork.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch (Exception exception) when (ownsBoundary && !unitOfWork.IsCompleted)
        {
            await SettleAfterFailureAsync(httpContext, unitOfWork, exception).ConfigureAwait(false);
            throw;
        }
        finally
        {
            if (ownsBoundary)
            {
                await unitOfWork.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Resolves the boundary options for one request: the attribute wins, then the configured convention.
    /// </summary>
    static AtriumUnitOfWorkOptions CreateOptions(
        AtriumUnitOfWorkAttribute? metadata,
        AtriumHttpApiOptions settings,
        string httpMethod)
    {
        var isSafe = httpMethod is "GET" or "HEAD" or "OPTIONS";
        var transaction = metadata?.Transaction ?? AtriumUnitOfWorkTransaction.Inherited;
        return new AtriumUnitOfWorkOptions
        {
            IsTransactional = transaction switch
            {
                AtriumUnitOfWorkTransaction.Enabled => true,
                AtriumUnitOfWorkTransaction.Disabled => false,
                _ => settings.TransactionBehavior switch
                {
                    AtriumUnitOfWorkTransactionBehavior.Enabled => true,
                    AtriumUnitOfWorkTransactionBehavior.Disabled => false,
                    _ => !isSafe,
                },
            },
            IsolationLevel = metadata is { } declared
                ? ToIsolationLevel(declared.Isolation) ?? settings.IsolationLevel
                : settings.IsolationLevel,
        };
    }

    /// <summary>
    /// Maps the declared level, whose values match <see cref="IsolationLevel"/> by design, so an unnamed
    /// level leaves the configured one in place.
    /// </summary>
    static IsolationLevel? ToIsolationLevel(AtriumUnitOfWorkIsolation isolation)
        => isolation == AtriumUnitOfWorkIsolation.Default ? null : (IsolationLevel)isolation;

    async ValueTask SettleAfterFailureAsync(
        HttpContext httpContext,
        IAtriumUnitOfWork unitOfWork,
        Exception failure)
    {
        try
        {
            // The application refused the request on purpose after recording why. That record is the point
            // of the call, so it is committed; anything else the method wrote is discarded with it. The rule
            // lives with the idempotency middleware too, because either one may own this boundary.
            if (AtriumUnitOfWorkRejection.KeepsRecordedWork(httpContext, failure))
            {
                await unitOfWork.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return;
            }

            await unitOfWork.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception settlementFailure)
        {
            // Never replace the failure the caller is owed with a cleanup problem: log it and rethrow the
            // original from the caller. A transaction that could not be rolled back is released when the
            // connection returns to the pool.
            logger.LogError(
                settlementFailure,
                "The unit of work could not be settled after an endpoint failed with {Failure}.",
                failure.GetType().Name);
        }
    }

}
