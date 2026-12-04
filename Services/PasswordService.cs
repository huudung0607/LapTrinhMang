using Microsoft.AspNetCore.Identity;

namespace NetworkProgramming.Services;

public class PasswordService
{
    static readonly object Owner = new();
    readonly PasswordHasher<object> _hasher = new();

    public string Hash(string password) => _hasher.HashPassword(Owner, password);

    /// <summary>Ít nhất 8 ký tự, có chữ hoa, chữ thường, số và ký tự đặc biệt.</summary>
    public static bool MeetsPolicy(string p) =>
        p.Length >= 8 && p.Any(char.IsUpper) && p.Any(char.IsLower) && p.Any(char.IsDigit) && p.Any(c => !char.IsLetterOrDigit(c));

    public bool Verify(string hash, string password) =>
        _hasher.VerifyHashedPassword(Owner, hash, password) != PasswordVerificationResult.Failed;
}
