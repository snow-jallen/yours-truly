namespace YoursTruly.Tests;

// A test that only means something on one platform used to start with
// `if (!OperatingSystem.IsWindows()) return;` — and so passed, silently, everywhere
// else. A pass on macOS that checked nothing is indistinguishable from one that
// checked everything. These skip instead, with the reason, so the run's summary says
// which platform did not run what.

/// <summary>A test that only applies on Windows; skipped, visibly, elsewhere.</summary>
public sealed class WindowsOnlyFactAttribute : FactAttribute
{
    public WindowsOnlyFactAttribute(string because)
    {
        if (!OperatingSystem.IsWindows())
            Skip = $"Windows only: {because}";
    }
}

/// <summary>A test that only applies on macOS and Linux; skipped, visibly, on
/// Windows.</summary>
public sealed class UnixOnlyFactAttribute : FactAttribute
{
    public UnixOnlyFactAttribute(string because)
    {
        if (OperatingSystem.IsWindows())
            Skip = $"macOS and Linux only: {because}";
    }
}
