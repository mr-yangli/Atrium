using System.Globalization;
using Microsoft.Extensions.Options;
using Atrium.Caching;
using Atrium.MultiTenancy;
using Atrium.Security;

namespace Atrium.Authorization;

/// <summary>Permission checking behavior.</summary>
public sealed class AtriumAuthorizationOptions
{
    /// <summary>
    /// Gets or sets how long a subject's effective grant set is cached. Grant changes invalidate the
    /// cache explicitly, so this bound only limits how long a stale entry survives in another process.
    /// </summary>
    public TimeSpan CacheDuration { get; set; } = TimeSpan.FromMinutes(1);

    internal void Validate()
    {
        if (CacheDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(CacheDuration), null, "The permission cache duration must be positive.");
        }
    }
}
