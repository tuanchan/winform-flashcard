using System.Text.Json;
using TocflQuiz.Models;

namespace TocflQuiz.Services;

// Preserve row IDs, revisions and tombstones separately from generated examples.
internal static class RemoteCardExampleStore
{
    private static readonly object Gate = new();
    private static string FilePath(CardSet course) => Path.Combine(course.BaseFolder ?? Path.GetDirectoryName(course.ConfigFilePath)!, "ServerCardExamples.json");
    private static Dictionary<string, JsonElement> Load(CardSet course)
    {
        var path = FilePath(course);
        return File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(path)) ?? new() : new();
    }
    public static void Apply(CardSet course, JsonElement row, bool deleted)
    {
        lock (Gate)
        {
            var rows = Load(course);
            var id = row.GetProperty("id").GetString()!;
            static long Revision(JsonElement value) => value.TryGetProperty("revision", out var r) && r.TryGetInt64(out var n) ? n : 0;
            if (rows.TryGetValue(id, out var current) && Revision(row) > 0 && Revision(current) >= Revision(row)) return;
            // Physical DELETE events have no deleted_at; retain a tombstone.
            var values = JsonSerializer.Deserialize<Dictionary<string, object?>>(row.GetRawText())!;
            if (deleted && (!row.TryGetProperty("deleted_at", out var at) || at.ValueKind == JsonValueKind.Null)) values["deleted_at"] = DateTime.UtcNow.ToString("O");
            rows[id] = JsonSerializer.SerializeToElement(values);
            var path = FilePath(course);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(rows));
            File.Move(temporary, path, true);
        }
    }
    public static GeminiExamplesPayload? TryGet(CardSet course, CardItem card)
    {
        lock (Gate)
        {
            var rows = Load(course).Values.Where(row => row.GetProperty("card_id").GetString() == card.Id).ToList();
            if (rows.Count == 0) return null;
            static string Read(JsonElement row, string field) => row.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
            return new GeminiExamplesPayload
            {
                Term = card.Term, Definition = card.Definition, Pinyin = card.Pinyin ?? "",
                UpdatedAt = rows.Select(row => Read(row, "updated_at")).OrderByDescending(value => value, StringComparer.Ordinal).FirstOrDefault() ?? "",
                Examples = rows.Where(row => string.IsNullOrWhiteSpace(Read(row, "deleted_at")))
                    .OrderBy(row => Read(row, "created_at")).ThenBy(row => Read(row, "id"))
                    .Select(row => new GeminiExampleItem { Source = Read(row, "example_text"), Vietnamese = Read(row, "meaning"), Note = Read(row, "pronunciation") }).ToList()
            };
        }
    }
}
