using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Motte.QuickSql;

/// <summary>Runs <see cref="MotteRetentionRunner"/> on the schedule in <see cref="MotteRetentionOptions"/>.</summary>
/// <remarks>
/// A failed pass is logged and the next interval tries again. It is not allowed to escape: a background
/// service that throws stops the host by default, and a cleanup problem must not take the application
/// down with it.
/// </remarks>
public sealed class MotteRetentionService(
    MotteRetentionRunner runner,
    IOptions<MotteRetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<MotteRetentionService> logger) : BackgroundService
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
                "The Motte retention schedule is idle: no module registered an {Participant} participant.",
                nameof(IMotteRetentionParticipant));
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
                    logger.LogError(exception, "The Motte retention pass failed. The next interval tries again.");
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
