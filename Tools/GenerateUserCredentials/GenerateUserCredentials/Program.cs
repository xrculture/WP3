using System.Security.Cryptography;

namespace GenerateUserCredentials
{
    internal class Program
    {
        private const int PasswordLength = 10;
        private const string Upper = "ABCDEFGHJKLMNPQRSTUVWXYZ";   // no I, O
        private const string Lower = "abcdefghijkmnopqrstuvwxyz";  // no l
        private const string Digits = "23456789";                  // no 0, 1
        private const string Symbols = "!@#$%^&*-_=+?";

        static int Main(string[] args)
        {
            // Usage: GenerateUserCredentials [userName] [admin|user]
            var userName = args.Length > 0 ? args[0] : Prompt("User name: ");
            userName = userName.Trim();

            if (!IsValidUserName(userName))
            {
                Console.Error.WriteLine($"Invalid user name '{userName}': it cannot be used as a folder name.");
                return 1;
            }

            var role = (args.Length > 1 ? args[1] : "user").Trim().ToLowerInvariant();
            if (role is not ("admin" or "user"))
            {
                Console.Error.WriteLine($"Invalid role '{role}': use 'admin' or 'user'.");
                return 1;
            }

            var password = GeneratePassword(PasswordLength);
            var hash = BCrypt.Net.BCrypt.HashPassword(password);

            Console.WriteLine($"User name : {userName}");
            Console.WriteLine($"Password  : {password}");
            Console.WriteLine($"Hash      : {hash}");
            Console.WriteLine($"Role      : {role}");
            Console.WriteLine();
            Console.WriteLine("credentials.txt line (TAB separated):");
            Console.WriteLine($"{userName}\t{hash}\t{role}");

            return 0;
        }

        private static string Prompt(string text)
        {
            Console.Write(text);
            return Console.ReadLine() ?? string.Empty;
        }

        // Same rules as AccountStore.IsValidUserName on the server
        private static bool IsValidUserName(string name) =>
            !string.IsNullOrWhiteSpace(name)
            && name is not ("." or "..")
            && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

        private static string GeneratePassword(int length)
        {
            var all = Upper + Lower + Digits + Symbols;

            // One character from each group guarantees a strong mix
            var chars = new List<char>(length)
            {
                Pick(Upper),
                Pick(Lower),
                Pick(Digits),
                Pick(Symbols)
            };

            while (chars.Count < length)
            {
                chars.Add(Pick(all));
            }

            // Fisher-Yates shuffle with a cryptographic RNG
            for (var i = chars.Count - 1; i > 0; i--)
            {
                var j = RandomNumberGenerator.GetInt32(i + 1);
                (chars[i], chars[j]) = (chars[j], chars[i]);
            }

            return new string(chars.ToArray());
        }

        private static char Pick(string set) => set[RandomNumberGenerator.GetInt32(set.Length)];
    }
}