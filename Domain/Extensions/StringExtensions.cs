using System.Security.Cryptography;

namespace Domain.Extensions;

public static class StringExtensions
{
    
    private const string Characters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string ReferenceCharacters = "abcdefghijklmnopqrstuvwxyz0123456789";

    public static string GenerateCode(int length = 10) => RandomNumberGenerator.GetString(Characters, length);

    /// <summary>
    /// A code for a transaction or ticket. The 62 random bits of 12 characters make a repetition practically impossible.
    /// </summary>
    public static string GenerateReference(int length = 12) =>
        RandomNumberGenerator.GetString(ReferenceCharacters, length);

    /// <summary>
    /// A code that is also a number for <see cref="ToLong"/>. Its 48 bits stay below 2^53 - 1, the highest order code
    /// that PayOS accepts, but are too few to rule out a repetition: check that the code is free.
    /// </summary>
    public static string GenerateOrderCode() => RandomNumberGenerator.GetHexString(12, lowercase: true);

    public static long ToLong(this string input)
    {
        return Convert.ToInt64(input, 16);
    }
    
    public static string RemoveSubstring(this string source, string toRemove)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(toRemove))
            return source;

        return source.Replace(toRemove, string.Empty);
    }
}