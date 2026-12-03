using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Atrium.Identity;

/// <summary>Password composition policy.</summary>
public interface IAtriumPasswordPolicy
{
    /// <summary>Returns a failure message when the password does not meet policy, otherwise <see langword="null"/>.</summary>
    string? Validate(string? password);
}
