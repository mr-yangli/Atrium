using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Atrium.QuickSql;

/// <summary>Runs <see cref="AtriumRetentionRunner"/> on the schedule in <see cref="AtriumRetentionOptions"/>.</summary>
/// <remarks>
/// A failed pass is logged and the next interval tries again. It is not allowed to escape: a background
/// service that throws stops the host by default, and a cleanup problem must not take the application
/// down with it.
/// </remarks>
public sealed class AtriumRetentionService(
    AtriumRetentionRunner runner,
    IOptions<AtriumRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<AtriumRetentionService> logger) : BackgroundService
{
    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.Enabled)
        {
            return;
        }

        if (runner.ParticipantCount == 0)
        {
            // Silent idleness is what makes "why is this table still growing" an afternoon of archaeology.
            logger.LogInformation(
                "The Atrium retention schedule is idle: no module registered an {Participant} participant.",
                nameof(IAtriumRetentionParticipant));
            return;
        }

        try
        {
            await Task.Delay(settings.StartupDelay, timeProvider, stoppingToken).ConfigureAwait(false);
            using var timer = new PeriodicTimer(settings.Interval, timeProvider);
            do
            {
                try
                {
                    await runner.RunAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    logger.LogError(exception, "The Atrium retention pass failed. The next interval tries again.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }
}
