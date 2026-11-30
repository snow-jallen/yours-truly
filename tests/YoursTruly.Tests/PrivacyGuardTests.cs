using System.Text.RegularExpressions;

namespace YoursTruly.Tests;

/// <summary>CLAUDE.md's first rule, made mechanical: nothing committed may hold a real
/// person's phone number or e-mail address.
///
/// This exists because the rule was once broken by a doc comment and a "synthetic"
/// fixture that were both copied from a real directory with the surname changed. The
/// numbers gave it away — they were not in the 555 range — and a reviewer had to notice.
/// Now the build notices.
///
/// Every phone number in the repository must be a 555 number, and every e-mail address
/// must be on a reserved domain (example.com/.org/.net, .example, .test, .invalid) or
/// one of the deliberately generic addresses below. If this fails on something you
/// wrote, change your data rather than this list.</summary>
public sealed partial class PrivacyGuardTests
{
    static readonly string[] Scanned =
        [".cs", ".axaml", ".md", ".json", ".yml", ".yaml", ".xml", ".props", ".csproj", ".sh", ".swift", ".txt"];

    static readonly string[] Skipped =
        ["bin", "obj", ".git", ".screenshots", "private", "node_modules", "Releases", "publish"];

    /// <summary>Addresses at real providers that belong to nobody: they test that a
    /// Gmail address is recognised as one, which an example.com address cannot.</summary>
    static readonly HashSet<string> GenericAddresses = new(StringComparer.OrdinalIgnoreCase)
    {
        "me@gmail.com", "you@gmail.com", "someone@gmail.com", "someone@googlemail.com",
        "jonathan@gmail.com", "club.mailbox@gmail.com", "someone@outlook.com",
        "me@fastmail.com", "someone@fastmail.com",
        "v@x.io", // the shortest address Redact has to cope with
    };

    [GeneratedRegex(@"(?<![\d+])(?:\+?1[ .-]?)?\(?([2-9]\d{2})\)?[ .-]?(\d{3})[ .-](\d{4})(?!\d)")]
    private static partial Regex Formatted();

    [GeneratedRegex(@"\+1([2-9]\d{2})(\d{3})(\d{4})(?!\d)")]
    private static partial Regex International();

    [GeneratedRegex(@"[A-Za-z0-9._%+\-]+@([A-Za-z0-9\-]+\.)+[A-Za-z]{2,}")]
    private static partial Regex Email();

    [Fact]
    public void No_committed_file_holds_a_real_phone_number_or_address()
    {
        var root = TestPaths.RepoRoot;
        Assert.NotNull(root);

        var problems = new List<string>();
        foreach (var file in Files(root!))
        {
            var text = File.ReadAllText(file);
            var name = Path.GetRelativePath(root!, file);

            foreach (Match m in Formatted().Matches(text).Concat(International().Matches(text)))
            {
                if (m.Groups[2].Value != "555")
                    problems.Add($"{name}: phone number {m.Value} is not a 555 number");
            }

            foreach (Match m in Email().Matches(text))
            {
                var address = m.Value.TrimEnd('.');
                if (!Reserved(address) && !GenericAddresses.Contains(address))
                    problems.Add($"{name}: e-mail address {address} is not on a reserved domain");
            }
        }

        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    static bool Reserved(string address)
    {
        var domain = address[(address.LastIndexOf('@') + 1)..].ToLowerInvariant();
        return domain is "example.com" or "example.org" or "example.net"
            || domain.EndsWith(".example", StringComparison.Ordinal)
            || domain.EndsWith(".test", StringComparison.Ordinal)
            || domain.EndsWith(".invalid", StringComparison.Ordinal)
            || domain.EndsWith(".example.com", StringComparison.Ordinal)
            || domain.EndsWith(".example.org", StringComparison.Ordinal);
    }

    static IEnumerable<string> Files(string root)
    {
        var pending = new Stack<string>([root]);
        while (pending.Count > 0)
        {
            var dir = pending.Pop();
            foreach (var sub in Directory.EnumerateDirectories(dir))
                if (!Skipped.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                    pending.Push(sub);
            foreach (var file in Directory.EnumerateFiles(dir))
                if (Scanned.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)
                    && Path.GetFileName(file) != nameof(PrivacyGuardTests) + ".cs")
                    yield return file;
        }
    }
}
