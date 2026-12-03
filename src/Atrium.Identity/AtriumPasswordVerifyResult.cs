using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace Atrium.Identity;

/// <summary>Outcome of verifying a password against a stored digest.</summary>
public enum AtriumPasswordVerifyResult
{
    /// <summary>Incorrect password, malformed digest, or empty stored value.</summary>
    Failure = 0,

    /// <summary>Correct password stored under the current work factor.</summary>
    Success = 1,

    /// <summary>
    /// Correct password, but stored with an older iteration count. Callers should re-hash and save, which
    /// is how raising <see cref="AtriumIdentityOptions.PasswordIterations"/> actually protects old rows.
    /// </summary>
    SuccessNeedsRehash = 2,
}
