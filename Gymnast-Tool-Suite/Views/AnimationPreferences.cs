namespace Gymnast_Tool_Suite.Views;

internal static class AnimationPreferences
{
    internal static string FilePath => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "Gymnast Tool Suite", "animation-unbake.txt");

    internal static ImportSettings Load(string path)
    {
        try
        {
            var value = File.ReadAllText(path).Trim();
            // Migrate the previous checkbox without losing an explicit opt-out.
            if (bool.TryParse(value,out bool enabled))
                return enabled ? new() : new(ImportMode.Original);
            if (value.Split(',') is [var name, var accuracy] &&
                Enum.TryParse<ImportMode>(name,out var mode) && Enum.IsDefined(mode) &&
                int.TryParse(accuracy,out int cm) && cm is 10 or 15 or 20)
                return new(mode,cm);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return new();
    }

    internal static void Save(string path,ImportSettings settings)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Formats.Atomic(path,temp => File.WriteAllText(temp,$"{settings.Mode},{settings.Tolerance}"));
    }
}
