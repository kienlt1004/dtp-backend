using System.Security.Cryptography;

namespace Infrastructure.Services;

/// <summary>Random password for an account created by someone else. Characters that look alike are left out.</summary>
public static class InitialPassword
{
    private const int Length = 16;
    private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const string Lower = "abcdefghijkmnpqrstuvwxyz";
    private const string Digits = "23456789";
    private const string Symbols = "@#*!?-";

    public static string Generate()
    {
        // One of each kind for the password policy, the rest from all of them
        char[] password =
        [
            .. RandomNumberGenerator.GetItems<char>(Upper, 1),
            .. RandomNumberGenerator.GetItems<char>(Lower, 1),
            .. RandomNumberGenerator.GetItems<char>(Digits, 1),
            .. RandomNumberGenerator.GetItems<char>(Symbols, 1),
            .. RandomNumberGenerator.GetItems<char>(Upper + Lower + Digits + Symbols, Length - 4)
        ];
        RandomNumberGenerator.Shuffle<char>(password);
        return new string(password);
    }
}
