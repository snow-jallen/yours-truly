using System.Security.Cryptography;

namespace YoursTruly.Tests;

/// <summary>The icons are drawn by assets/draw-icon.swift, but only on a Mac, by
/// assets/build-icons.sh, and the results are committed so nobody else needs one.
/// That leaves room to change the drawing and forget the script — and then every
/// release ships the old icon with nothing to say so.
///
/// build-icons.sh writes the drawing's hash beside it. If the drawing has changed
/// since, the icons in the repository were not made from it.</summary>
public sealed class IconsTests
{
    [Fact]
    public void The_committed_icons_were_drawn_from_the_committed_drawing()
    {
        var root = TestPaths.RepoRoot;
        Assert.NotNull(root);

        var drawing = Path.Combine(root!, "assets", "draw-icon.swift");
        var recorded = File.ReadAllText(Path.Combine(root!, "assets", "draw-icon.swift.sha256")).Trim();

        Assert.True(recorded == HashOf(drawing),
            "assets/draw-icon.swift has changed since the icons were last drawn from it. " +
            "Run assets/build-icons.sh on a Mac and commit what it writes.");
    }

    /// <summary>SHA-256 of the file with carriage returns removed, as build-icons.sh
    /// computes it, so a Windows checkout with CRLF endings agrees with a Mac.</summary>
    static string HashOf(string path)
    {
        var bytes = File.ReadAllBytes(path).Where(b => b != (byte)'\r').ToArray();
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }
}
