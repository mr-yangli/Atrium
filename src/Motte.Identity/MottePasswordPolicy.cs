using Microsoft.Extensions.Options;

using Motte.Conventions;
using Microsoft.Extensions.DependencyInjection;

namespace Motte.Identity;

/// <inheritdoc />
[MotteRegisterServices(ServiceLifetime.Singleton)]
public sealed class MottePasswordPolicy(IOptions<MotteIdentityOptions> options) : IMottePasswordPolicy
{
    /// <inheritdoc />
    public string? Validate(string? password)
    {
        var settings = options.Value;
        if (string.IsNullOrEmpty(password) || password.Length < settings.PasswordMinLength)
        {
            return $"The password must be at least {settings.PasswordMinLength} characters long.";
        }

        var hasDigit = false;
        var hasUpper = false;
        var hasLower = false;
        foreach (var character in password)
        {
            hasDigit |= char.IsAsciiDigit(character);
            hasUpper |= char.IsAsciiLetterUpper(character);
            hasLower |= char.IsAsciiLetterLower(character);
        }

        if (settings.PasswordRequireDigit && !hasDigit)
        {
            return "The password must contain a digit.";
        }

        if (settings.PasswordRequireUppercase && !hasUpper)
        {
            return "The password must contain an upper-case letter.";
        }

        if (settings.PasswordRequireLowercase && !hasLower)
        {
            return "The password must contain a lower-case letter.";
        }

        return null;
    }
}
