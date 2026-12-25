namespace UsageLens.Core.Storage;

public sealed record AntigravityDataRoot(
    string ProductName,
    string RootDirectory,
    string ConversationsDirectory,
    string AnnotationsDirectory,
    string SummaryDatabasePath);

public static class AntigravityDataRoots
{
    private static readonly string[] ProductFolders =
    [
        "antigravity",
        "antigravity-ide",
        "antigravity-cli",
        "antigravity-idea"
    ];

    public static IReadOnlyList<AntigravityDataRoot> Discover(string? geminiBaseDirectory = null)
    {
        var baseDir = string.IsNullOrWhiteSpace(geminiBaseDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini")
            : geminiBaseDirectory;

        var roots = new List<AntigravityDataRoot>(ProductFolders.Length);
        foreach (var folder in ProductFolders)
        {
            var rootDir = Path.Combine(baseDir, folder);
            if (!Directory.Exists(rootDir))
            {
                continue;
            }

            roots.Add(new AntigravityDataRoot(
                folder,
                rootDir,
                Path.Combine(rootDir, "conversations"),
                Path.Combine(rootDir, "annotations"),
                Path.Combine(rootDir, "conversation_summaries.db")));
        }

        return roots;
    }
}
