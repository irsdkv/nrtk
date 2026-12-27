using Godot;
using File = System.IO.File;

namespace Nrtk;

internal static class LocalFile
{
    private static string PathFor(string name) => ProjectSettings.GlobalizePath($"user://{name}.json");

    public static string Explain(Exception error) => error switch
    {
        UnauthorizedAccessException => "Нет доступа к каталогу данных приложения.",
        System.Text.Json.JsonException => "Проверьте формат и целостность файла.",
        IOException => "Проверьте доступ к файлу и свободное место на диске.",
        _ => error.Message
    };

    public static string? Read(string name)
    {
        try { return File.ReadAllText(PathFor(name)); }
        catch (FileNotFoundException) { return null; }
    }

    // Validate the bytes on disk before replacing the previous save on the same volume.
    public static void Write(string name, string json, Action<string> validate)
    {
        string path = PathFor(name);
        string temp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temp, json);
            string saved = File.ReadAllText(temp);
            if (saved != json) throw new IOException("Не все данные записаны.");
            validate(saved);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }
}
