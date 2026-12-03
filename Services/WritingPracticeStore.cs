#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TocflQuiz.Services
{
    /// <summary>
    /// Local-only storage for generated writing exercises. This directory is
    /// deliberately outside Dataset, so these files never enter dataset sync.
    /// </summary>
    public static class WritingPracticeStore
    {
        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true
        };

        private static string StoreDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "FlashCards",
            "WritingPractices");

        public sealed class SaveRequest
        {
            public string Name { get; set; } = "";
            public string GroupType { get; set; } = "course";
            public string GroupId { get; set; } = "";
            public string GroupName { get; set; } = "";
            public JsonElement Writing { get; set; }
        }

        private sealed class StoredWriting
        {
            public int SchemaVersion { get; set; } = 1;
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string GroupType { get; set; } = "course";
            public string GroupId { get; set; } = "";
            public string GroupName { get; set; } = "";
            public DateTime CreatedAt { get; set; }
            public JsonElement Writing { get; set; }
        }

        public static object Save(string json)
        {
            var request = JsonSerializer.Deserialize<SaveRequest>(json, JsonOptions)
                ?? throw new InvalidOperationException("Dữ liệu lưu bài viết không hợp lệ.");
            if (request.Writing.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException("Hãy tạo hoặc import một đoạn viết trước khi lưu.");

            var displayName = NormalizeDisplayName(request.Name);
            var groupName = string.IsNullOrWhiteSpace(request.GroupName)
                ? "Chưa phân loại"
                : request.GroupName.Trim();
            var id = $"{MakeFilePart(displayName)}--{Guid.NewGuid():N}";
            var stored = new StoredWriting
            {
                Id = id,
                Name = displayName,
                GroupType = string.Equals(request.GroupType, "topic", StringComparison.OrdinalIgnoreCase) ? "topic" : "course",
                GroupId = (request.GroupId ?? "").Trim(),
                GroupName = groupName,
                CreatedAt = DateTime.Now,
                Writing = request.Writing.Clone()
            };

            Directory.CreateDirectory(StoreDir);
            var path = Path.Combine(StoreDir, id + ".json");
            File.WriteAllText(path, JsonSerializer.Serialize(stored, JsonOptions), Utf8NoBom);
            return ToListItem(stored);
        }

        public static object List()
        {
            if (!Directory.Exists(StoreDir))
                return Array.Empty<object>();

            var items = new List<object>();
            foreach (var path in Directory.EnumerateFiles(StoreDir, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var stored = JsonSerializer.Deserialize<StoredWriting>(File.ReadAllText(path, Utf8NoBom), JsonOptions);
                    if (stored == null || stored.Writing.ValueKind != JsonValueKind.Object)
                        continue;
                    stored.Id = Path.GetFileNameWithoutExtension(path);
                    items.Add(ToListItem(stored));
                }
                catch
                {
                    // One damaged local file must not hide the remaining library.
                }
            }

            return items;
        }

        public static object Load(string json)
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            var id = doc.RootElement.TryGetProperty("id", out var idElement)
                ? idElement.GetString() ?? ""
                : "";
            id = Path.GetFileName(id.Trim());
            if (string.IsNullOrWhiteSpace(id))
                throw new InvalidOperationException("Chưa chọn file JSON.");

            var path = Path.Combine(StoreDir, id + ".json");
            if (!File.Exists(path))
                throw new FileNotFoundException("Không tìm thấy file JSON đã chọn.");

            var stored = JsonSerializer.Deserialize<StoredWriting>(File.ReadAllText(path, Utf8NoBom), JsonOptions)
                ?? throw new InvalidOperationException("File JSON không hợp lệ.");
            return new { id, stored.Name, writing = stored.Writing };
        }

        private static object ToListItem(StoredWriting item) => new
        {
            item.Id,
            item.Name,
            item.GroupType,
            item.GroupId,
            item.GroupName,
            item.CreatedAt
        };

        private static string NormalizeDisplayName(string? value)
        {
            var name = (value ?? "").Trim();
            if (name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                name = name.Substring(0, name.Length - 5).Trim();
            if (string.IsNullOrWhiteSpace(name))
                throw new InvalidOperationException("Tên file JSON không được để trống.");
            return name.Length <= 100 ? name : name.Substring(0, 100).Trim();
        }

        private static string MakeFilePart(string value)
        {
            var invalid = Path.GetInvalidFileNameChars();
            var chars = value.Select(ch => invalid.Contains(ch) ? '-' : ch).ToArray();
            var result = new string(chars).Trim(' ', '.');
            return string.IsNullOrWhiteSpace(result) ? "writing" : result;
        }
    }
}
