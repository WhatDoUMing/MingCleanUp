using System;
using System.IO;
using System.Text.Json;

namespace MingCleanUp.Review;

internal sealed class ReviewPreferenceStore
{
    internal const string FileName = "review-choice.json";
    private const int Version = 1;
    private const string Isolate = "isolate";
    private const string Permanent = "permanent";

    private readonly string _directory;
    private readonly string _path;

    internal ReviewPreferenceStore(string directory)
    {
        _directory = Path.GetFullPath(directory);
        _path = Path.Combine(_directory, FileName);
    }

    internal bool? Read()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > 1024)
                return null;

            using var document = JsonDocument.Parse(stream);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.GetPropertyCount() != 2 ||
                !root.TryGetProperty("version", out var version) ||
                version.ValueKind != JsonValueKind.Number ||
                !version.TryGetInt32(out var value) || value != Version ||
                !root.TryGetProperty("disposition", out var disposition) ||
                disposition.ValueKind != JsonValueKind.String)
                return null;

            return disposition.GetString() switch
            {
                Isolate => true,
                Permanent => false,
                _ => null
            };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal bool TryUpdate(bool? useIsolation)
    {
        try
        {
            if (useIsolation is bool value)
                Save(value);
            else
                Clear();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private void Save(bool useIsolation)
    {
        Directory.CreateDirectory(_directory);
        string temporaryPath = Path.Combine(_directory, $".review-choice.{Guid.NewGuid():N}.tmp");
        bool ownsTemporaryFile = false;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporaryFile = true;
                using (var json = new Utf8JsonWriter(stream))
                {
                    json.WriteStartObject();
                    json.WriteNumber("version", Version);
                    json.WriteString("disposition", useIsolation ? Isolate : Permanent);
                    json.WriteEndObject();
                    json.Flush();
                }
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporaryPath, _path, overwrite: true);
            ownsTemporaryFile = false;
        }
        finally
        {
            if (ownsTemporaryFile)
                TryRemoveTemporaryFile(temporaryPath);
        }
    }

    private void Clear()
    {
        try
        {
            File.Delete(_path);
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static void TryRemoveTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
        }
    }
}
