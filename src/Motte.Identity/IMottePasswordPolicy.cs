namespace Motte.Identity;

/// <summary>Password composition policy.</summary>
public interface IMottePasswordPolicy
{
    /// <summary>Returns a failure message when the password does not meet policy, otherwise <see langword="null"/>.</summary>
    string? Validate(string? password);
}
