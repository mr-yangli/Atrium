namespace Atrium.Settings;

/// <summary>Setting resolution settings.</summary>
public sealed class AtriumSettingsOptions
{
    /// <summary>
    /// Configuration prefix for the deployment level of the override chain. A key below it outranks a
    /// declared default but loses to a tenant or subject row, which is what lets an operator pin a value
    /// without editing data.
    /// </summary>
    public string ConfigurationPrefix { get; set; } = "Atrium:Settings";

    /// <summary>
    /// How long an effective value may be reused. Keep this short: a setting is usually changed to take
    /// effect now, and a long cache turns a support conversation into "it worked after ten minutes".
    /// Zero disables caching, which is the right choice for a single node deployment.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromSeconds(30);

    internal void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ConfigurationPrefix);
        if (CacheDuration < TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(CacheDuration),
                null,
                "The setting cache lifetime cannot be negative; use zero to disable caching.");
        }
    }
}
