using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SparkXPenPlotter.Services;

/// <summary>Something the app writes on the disk to find it again the next time. A problem with the disk never stops the app.</summary>
public sealed class MemoryFile<T>(string name, bool isIndented = false) where T : class
{
    private readonly string _path = Path.Combine(DataFolder.Path, name);

    private readonly JsonSerializerOptions _format = new()
    {
        WriteIndented = isIndented,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    /// <summary>Null without a file, or with a damaged one.</summary>
    public T? Read()
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(_path), _format);
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            return null;
        }
    }

    public void Write(T content)
    {
        try
        {
            // Written aside and then renamed: an interruption cannot leave half a file. The content has to be on the disk
            // before the new name is, or after a blackout the file could be empty
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string temporary = _path + ".tmp";
            using (FileStream file = File.Create(temporary))
            {
                JsonSerializer.Serialize(file, content, _format);
                file.Flush(flushToDisk: true);
            }
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            // Only what had to be remembered is lost: not worth stopping the user
        }
    }

    public void Delete()
    {
        try
        {
            File.Delete(_path);
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            // It will be written over the next time
        }
    }

    /// <summary>
    /// Gives the file another name, with the date: it is not read any more, but what is in it is not lost. Returns the new
    /// path, or null when nothing has been moved.
    /// </summary>
    public string? SetAside()
    {
        string aside = Path.ChangeExtension(_path, null) + $"_{DateTime.Now:yyyy-MM-dd_HHmmss}" + Path.GetExtension(_path);
        try
        {
            if (!File.Exists(_path)) return null;

            File.Move(_path, aside);
            return aside;
        }
        catch (Exception ex) when (IsFileProblem(ex))
        {
            return null;
        }
    }

    private static bool IsFileProblem(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or ArgumentException;
}
