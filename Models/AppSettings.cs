using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TocflQuiz.Models
{
    public sealed class GeminiAppSettings
    {
        public string ApiKey { get; set; } = "";
        public string Model { get; set; } = "gemini-2.0-flash-lite";
    }

    public sealed class PixabayAppSettings
    {
        public string ApiKey { get; set; } = "";
    }

    public sealed class AuthAppSettings
    {
        public string AccessToken { get; set; } = "";
        public string RefreshToken { get; set; } = "";
        public string UserEmail { get; set; } = "";
        public string UserDisplayName { get; set; } = "";
        public string UserAvatarUrl { get; set; } = "";
        public string UserId { get; set; } = "";
        public string LastSyncAt { get; set; } = "";
        public HashSet<string> PendingSyncCourseIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PendingSyncTopicIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PendingDeleteCourseServerIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> PendingDeleteTopicServerIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public string SyncV2DeltaCursor { get; set; } = "";
        public Dictionary<string, AccountSyncCursor> AccountCursors { get; set; } = new();
        public int AccountPullVersion { get; set; }
        public HashSet<string> AccountDirtyTables { get; set; } = new();
        public List<SyncMutation> PendingMutations { get; set; } = new();
        public List<SyncMutation> DeadLetterMutations { get; set; } = new();
    }

    public sealed class SyncMutation
    {
        public string Table { get; set; } = "";
        public string EntityId { get; set; } = "";
        public string? RemoteId { get; set; }
        public string Operation { get; set; } = "upsert";
        public string MutationId { get; set; } = Guid.NewGuid().ToString();
        public long BaseRevision { get; set; }
        public string PayloadJson { get; set; } = "{}";
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
        public int Attempts { get; set; }
        public string LastError { get; set; } = "";
    }

    public sealed class AccountSyncCursor
    {
        public string UpdatedAt { get; set; } = "";
        public string Id { get; set; } = "";
    }

    // Account-local cache metadata and durable writes; never cached credentials.
    public sealed class AccountSyncCache
    {
        public int AccountPullVersion { get; set; }
        public string DatasetRoot { get; set; } = "";
        public string LastSyncAt { get; set; } = "";
        public Dictionary<string, AccountSyncCursor> Cursors { get; set; } = new();
        public HashSet<string> DirtyTables { get; set; } = new();
        public List<SyncMutation> Pending { get; set; } = new();
        public List<SyncMutation> DeadLetters { get; set; } = new();
        public HashSet<string> PendingCourses { get; set; } = new();
        public HashSet<string> PendingTopics { get; set; } = new();
        public HashSet<string> DeletedCourses { get; set; } = new();
        public HashSet<string> DeletedTopics { get; set; } = new();
    }

    public sealed class AppSettings
    {
        public string DeviceId { get; set; } = "";
        public int LearnSettingsVersion { get; set; }
        public string DatasetRoot { get; set; } = "";
        public string AnonymousDatasetRoot { get; set; } = "";
        public Dictionary<string, AccountSyncCache> AccountCaches { get; set; } = new();
        public Dictionary<string, QuizPreference> QuizPreferences { get; set; } = new();
        public GeminiAppSettings Gemini { get; set; } = new();
        public PixabayAppSettings Pixabay { get; set; } = new();
        public AuthAppSettings Auth { get; set; } = new();
    }
}
