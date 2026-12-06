using System.Security.Cryptography;
namespace Komunalines.Core;
public static class Passwords
{

    // PBKDF2 kartojimų skaičius.
    private const int Iterations = 600_000;

    // Sukuriama atsitiktinė druska ir slaptažodžio maiša.
    public static string Hash(string password)
    {
        if (string.IsNullOrWhiteSpace(password) || password.Length < 8 || password.Length > 128)
            throw new ArgumentException("Slaptažodis turi turėti 8–128 simbolius.");
        byte[] salt = RandomNumberGenerator.GetBytes(16);
        byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(salt) + ":" + Convert.ToBase64String(hash);
    }

    // Tikrinant slaptažodį perskaičiuojama maiša ir palyginamas rezultatas.
    public static bool Verify(string password, string encoded)
    {
        if (string.IsNullOrEmpty(password) || password.Length > 128 || string.IsNullOrEmpty(encoded))
            return false;
        try
        {
            var parts = encoded.Split(':');
            if (parts.Length != 2)
                return false;
            var salt = Convert.FromBase64String(parts[0]);
            var expected = Convert.FromBase64String(parts[1]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
