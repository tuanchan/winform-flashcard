#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public sealed partial class SupabaseSyncService
    {
        public void PrepareCachedAccount()
        {
            var settings = SettingsService.Load();
            if (string.IsNullOrWhiteSpace(settings.Auth?.UserId)) return;
            ActivateAccountCache(settings, settings.Auth.UserId);
            SettingsService.Save(settings);
        }

        private async Task PrepareAuthenticatedAccountAsync(JsonElement response)
        {
            if (!response.TryGetProperty("access_token", out var token) ||
                string.IsNullOrWhiteSpace(token.GetString())) return;
            if (!response.TryGetProperty("user", out var user) ||
                !user.TryGetProperty("id", out var id) || string.IsNullOrWhiteSpace(id.GetString())) return;
            StopRealtime();
            await _mutationGate.WaitAsync();
            try
            {
                lock (_syncV2QueueLock)
                {
                    var settings = SettingsService.Load();
                    ActivateAccountCache(settings, id.GetString()!);
                    SettingsService.Save(settings);
                }
            }
            finally { _mutationGate.Release(); }
        }

        private static void SaveAccountCache(AppSettings settings)
        {
            var auth = settings.Auth;
            if (string.IsNullOrWhiteSpace(auth?.UserId)) return;
            settings.AccountCaches ??= new();
            settings.AccountCaches[auth.UserId] = new AccountSyncCache
            {
                DatasetRoot = CardSetStorage.DatasetRoot,
                LastSyncAt = auth.LastSyncAt,
                Cursors = new(auth.AccountCursors ?? new()),
                AccountPullVersion = auth.AccountPullVersion,
                DirtyTables = new(auth.AccountDirtyTables ?? new()),
                Pending = auth.PendingMutations?.ToList() ?? new(),
                DeadLetters = auth.DeadLetterMutations?.ToList() ?? new(),
                PendingCourses = new(auth.PendingSyncCourseIds ?? new()),
                PendingTopics = new(auth.PendingSyncTopicIds ?? new()),
                DeletedCourses = new(auth.PendingDeleteCourseServerIds ?? new()),
                DeletedTopics = new(auth.PendingDeleteTopicServerIds ?? new())
            };
        }

        private static void ActivateAccountCache(AppSettings settings, string ownerId)
        {
            if (!Guid.TryParse(ownerId, out _)) throw new InvalidDataException("Invalid account ID");
            settings.AccountCaches ??= new();
            var previousOwner = settings.Auth?.UserId ?? "";
            var sameOwner = string.Equals(previousOwner, ownerId, StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(settings.AnonymousDatasetRoot))
                settings.AnonymousDatasetRoot = previousOwner.Length == 0
                    ? CardSetStorage.DatasetRoot
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FlashCards", "AnonymousCache");
            SaveAccountCache(settings);
            if (!settings.AccountCaches.TryGetValue(ownerId, out var cache))
            {
                cache = new AccountSyncCache
                {
                    DatasetRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "FlashCards", "AccountCache", ownerId)
                };
                settings.AccountCaches[ownerId] = cache;
            }
            if (!sameOwner)
            {
                settings.Auth = new AuthAppSettings
                {
                    UserId = ownerId, LastSyncAt = cache.LastSyncAt,
                    AccountCursors = cache.Cursors, AccountDirtyTables = cache.DirtyTables,
                    AccountPullVersion = cache.AccountPullVersion,
                    PendingMutations = cache.Pending,
                    DeadLetterMutations = cache.DeadLetters,
                    PendingSyncCourseIds = cache.PendingCourses, PendingSyncTopicIds = cache.PendingTopics,
                    PendingDeleteCourseServerIds = cache.DeletedCourses, PendingDeleteTopicServerIds = cache.DeletedTopics
                };
            }
            settings.DatasetRoot = cache.DatasetRoot;
            CardSetStorage.ConfigureDatasetRoot(cache.DatasetRoot);
            CardSetStorage.AccountScoped = true;
        }

        private async Task ReleaseAccountCacheAsync()
        {
            StopRealtime();
            await _mutationGate.WaitAsync();
            try
            {
                lock (_syncV2QueueLock)
                {
                    var settings = SettingsService.Load();
                    SaveAccountCache(settings);
                    settings.Auth = new AuthAppSettings();
                    settings.DatasetRoot = settings.AnonymousDatasetRoot;
                    CardSetStorage.ConfigureDatasetRoot(settings.DatasetRoot);
                    CardSetStorage.AccountScoped = true;
                    SettingsService.Save(settings);
                }
            }
            finally { _mutationGate.Release(); }
        }
    }
}
