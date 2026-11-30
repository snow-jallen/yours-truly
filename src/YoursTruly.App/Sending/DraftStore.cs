using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using YoursTruly.Core.Diagnostics;
using YoursTruly.Core.Domain;

namespace YoursTruly.App.Sending;

/// <summary>A message being written and not yet sent.</summary>
public sealed record Draft(string Subject, string Body, Channel? Via)
{
    public bool IsEmpty => Subject.Trim().Length == 0 && Body.Trim().Length == 0;
}

/// <summary>Keeps one unsent message per list, so closing the window, opening another
/// list or an update restarting the app does not throw away what was typed.
///
/// Kept with the app's settings rather than in the list, because the list is the user's
/// document and a half-written message is not part of it — and in a file of its own
/// rather than in settings.json, which is read and written for every other reason. Each
/// file is named by a hash of the list's path, so nothing about the list can be read off
/// the name, and is readable by its owner only, since a draft can say anything. Written
/// to a temporary file and moved into place, so a crash half way leaves the old draft
/// rather than half of the new one. Nothing about what it says is ever logged.</summary>
public sealed class DraftStore(string folder)
{
    /// <summary>Beside the settings file, whichever settings file is in use — so the
    /// tests, which keep theirs in a temporary folder, keep their drafts there too.</summary>
    public static DraftStore Beside(string settingsPath) =>
        new(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(settingsPath)) ?? ".", "drafts"));

    public string Folder => folder;

    public string FileFor(string listPath)
    {
        var key = Path.GetFullPath(listPath);
        if (!OperatingSystem.IsLinux()) key = key.ToUpperInvariant();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));
        return Path.Combine(folder, $"{hash}.json");
    }

    public Draft? Load(string listPath)
    {
        try
        {
            var file = FileFor(listPath);
            if (!File.Exists(file)) return null;
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(file));
            if (stored is null) return null;
            return new Draft(stored.Subject ?? "", stored.Body ?? "",
                stored.Via is { Length: > 0 } via ? Channels.FromWire(via) : null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            Log.Failure("draft.load", e);
            return null;
        }
    }

    /// <summary>Saves this as the list's draft, or forgets the draft when it is empty.</summary>
    public void Save(string listPath, Draft draft)
    {
        if (draft.IsEmpty) { Clear(listPath); return; }

        try
        {
            OwnerOnly.Folder(folder);
            var file = FileFor(listPath);
            var temporary = file + ".tmp";
            var json = JsonSerializer.Serialize(new Stored(draft.Subject, draft.Body, draft.Via?.ToWire()));
            using (var stream = new FileStream(temporary, OwnerOnly.NewFile()))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                writer.Write(json);
            File.Move(temporary, file, overwrite: true);
            OwnerOnly.File(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Failure("draft.save", e);
        }
    }

    public void Clear(string listPath)
    {
        try
        {
            var file = FileFor(listPath);
            if (File.Exists(file)) File.Delete(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Failure("draft.clear", e);
        }
    }

    /// <summary>Forgets the draft once it has been sent — unless it has been changed
    /// since, which means somebody is already writing the next one.</summary>
    public void ClearIfStill(string listPath, Draft sent)
    {
        if (Load(listPath) is { } now && now.Subject == sent.Subject && now.Body == sent.Body)
            Clear(listPath);
    }

    private sealed record Stored(string? Subject, string? Body, string? Via);
}
