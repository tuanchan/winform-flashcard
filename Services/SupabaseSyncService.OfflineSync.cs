#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public sealed partial class SupabaseSyncService
    {
        private readonly CancellationTokenSource _retryCts = new();
        private Task? _retryTask;

        private void StartRetryLoop()
        {
            lock (_deferredMutationLock)
            {
                if (_retryTask == null || _retryTask.IsCompleted)
                {
                    _retryTask = Task.Run(() => RunRetryLoopAsync(_retryCts.Token));
                }
            }
        }

        private async Task RunRetryLoopAsync(CancellationToken ct)
        {
            // Initial delay before first check to let application initialize
            try { await Task.Delay(TimeSpan.FromSeconds(15), ct); }
            catch (OperationCanceledException) { return; }

            while (!ct.IsCancellationRequested)
            {
                try
                {
                    if (IsLoggedIn && !IsSyncing && !IsApplyingRemote)
                    {
                        ReviveTransientSyncV2Failures();
                        // Pull is independent of the upload backlog and also
                        // recovers changes missed while the WebSocket was down.
                        await PullAccountChangesAsync(ct);
                        var settings = SettingsService.Load();
                        var auth = settings.Auth;
                        if (auth != null && auth.PendingMutations.Count > 0 &&
                            System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                        {
                            await ProcessPendingSyncV2MutationsAsync();
                        }
                        if (auth != null && (
                            auth.PendingSyncCourseIds.Count > 0 ||
                            auth.PendingSyncTopicIds.Count > 0 ||
                            auth.PendingDeleteCourseServerIds.Count > 0 ||
                            auth.PendingDeleteTopicServerIds.Count > 0))
                        {
                            if (System.Net.NetworkInformation.NetworkInterface.GetIsNetworkAvailable())
                            {
                                await ProcessPendingSyncQueueAsync();
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error in background retry sync loop: {ex}");
                }

                try { await Task.Delay(TimeSpan.FromSeconds(30), ct); }
                catch (OperationCanceledException) { return; }
            }
        }

        private async Task ProcessPendingSyncQueueAsync()
        {
            await _mutationGate.WaitAsync();
            var converted = 0;
            try
            {
                if (!IsLoggedIn || IsSyncing || IsApplyingRemote)
                    return;

                var settings = SettingsService.Load();
                var auth = settings.Auth;
                if (auth == null) return;

                var pendingCourses = auth.PendingSyncCourseIds.ToList();
                var pendingTopics = auth.PendingSyncTopicIds.ToList();
                var pendingDeleteCourses = auth.PendingDeleteCourseServerIds.ToList();
                var pendingDeleteTopics = auth.PendingDeleteTopicServerIds.ToList();

                if (pendingCourses.Count == 0 && pendingTopics.Count == 0 &&
                    pendingDeleteCourses.Count == 0 && pendingDeleteTopics.Count == 0)
                {
                    return;
                }

                await EnsureValidTokenAsync();
                foreach (var topicId in pendingTopics)
                {
                    var topic = TopicStorage.LoadAllTopics().FirstOrDefault(t => string.Equals(t.Id, topicId, StringComparison.OrdinalIgnoreCase));
                    if (topic != null)
                    {
                        EnqueueSyncV2Mutation(BuildTopicMutation(topic));
                        converted++;
                    }
                    RemovePendingTopicSync(topicId);
                }
                foreach (var courseId in pendingCourses)
                {
                    var course = CardSetStorage.LoadAllSetsSafe().FirstOrDefault(c => string.Equals(c.Id, courseId, StringComparison.OrdinalIgnoreCase));
                    if (course != null)
                    {
                        EnqueueSyncV2Mutation(BuildCourseMutation(course));
                        course.Items = CardSetStorage.LoadVocabularyItems(course);
                        foreach (var card in course.Items)
                            EnqueueSyncV2Mutation(BuildCardMutation(course, card));
                        converted += 1 + course.Items.Count;
                    }
                    RemovePendingCourseSync(courseId);
                }
                foreach (var serverId in pendingDeleteCourses)
                {
                    if (await ConvertLegacyDeleteAsync("courses", serverId)) converted++;
                    RemovePendingDeleteCourseSync(serverId);
                }
                foreach (var serverId in pendingDeleteTopics)
                {
                    if (await ConvertLegacyDeleteAsync("topics", serverId)) converted++;
                    RemovePendingDeleteTopicSync(serverId);
                }
                ServerLogService.Log($"Background Queue: Đã chuyển {converted} mục legacy thành mutation v2 theo row.");
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Background Queue LỖI: {ex.Message}");
                Debug.WriteLine($"Supabase background queue sync failed: {ex}");
            }
            finally
            {
                _mutationGate.Release();
            }
            if (converted > 0)
                await ProcessPendingSyncV2MutationsAsync();
        }

        private async Task<bool> ConvertLegacyDeleteAsync(string table, string serverId)
        {
            using var response = await SendRequestAsync(
                HttpMethod.Get,
                $"/rest/v1/{table}?id=eq.{Uri.EscapeDataString(serverId)}&select=id,revision");
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"Không đọc được revision delete legacy {table}/{serverId}: HTTP {(int)response.StatusCode}");
            var content = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind != JsonValueKind.Array ||
                document.RootElement.GetArrayLength() == 0)
                return true;
            var row = document.RootElement[0];
            var revision = row.TryGetProperty("revision", out var value) ? value.GetInt64() : 0;
            EnqueueSyncV2Mutation(new SyncMutation
            {
                Table = table,
                EntityId = serverId,
                RemoteId = serverId,
                Operation = "delete",
                MutationId = Guid.NewGuid().ToString(),
                BaseRevision = revision,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    deleted_at = DateTime.UtcNow.ToString("O")
                })
            });
            return true;
        }

        private void AddPendingCourseSync(string courseId)
        {
            if (string.IsNullOrWhiteSpace(courseId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth == null) settings.Auth = new AuthAppSettings();
            if (settings.Auth.PendingSyncCourseIds.Add(courseId))
            {
                SettingsService.Save(settings);
            }
        }

        private void RemovePendingCourseSync(string courseId)
        {
            if (string.IsNullOrWhiteSpace(courseId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth != null && settings.Auth.PendingSyncCourseIds.Remove(courseId))
            {
                SettingsService.Save(settings);
            }
        }

        private void AddPendingTopicSync(string topicId)
        {
            if (string.IsNullOrWhiteSpace(topicId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth == null) settings.Auth = new AuthAppSettings();
            if (settings.Auth.PendingSyncTopicIds.Add(topicId))
            {
                SettingsService.Save(settings);
            }
        }

        private void RemovePendingTopicSync(string topicId)
        {
            if (string.IsNullOrWhiteSpace(topicId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth != null && settings.Auth.PendingSyncTopicIds.Remove(topicId))
            {
                SettingsService.Save(settings);
            }
        }

        private void AddPendingDeleteCourseSync(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth == null) settings.Auth = new AuthAppSettings();
            if (settings.Auth.PendingDeleteCourseServerIds.Add(serverId))
            {
                SettingsService.Save(settings);
            }
        }

        private void RemovePendingDeleteCourseSync(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth != null && settings.Auth.PendingDeleteCourseServerIds.Remove(serverId))
            {
                SettingsService.Save(settings);
            }
        }

        private void AddPendingDeleteTopicSync(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth == null) settings.Auth = new AuthAppSettings();
            if (settings.Auth.PendingDeleteTopicServerIds.Add(serverId))
            {
                SettingsService.Save(settings);
            }
        }

        private void RemovePendingDeleteTopicSync(string serverId)
        {
            if (string.IsNullOrWhiteSpace(serverId)) return;
            var settings = SettingsService.Load();
            if (settings.Auth != null && settings.Auth.PendingDeleteTopicServerIds.Remove(serverId))
            {
                SettingsService.Save(settings);
            }
        }

        public void ClearAllPendingSync()
        {
            var settings = SettingsService.Load();
            if (settings.Auth != null)
            {
                settings.Auth.PendingSyncCourseIds.Clear();
                settings.Auth.PendingSyncTopicIds.Clear();
                settings.Auth.PendingDeleteCourseServerIds.Clear();
                settings.Auth.PendingDeleteTopicServerIds.Clear();
                SettingsService.Save(settings);
            }
        }
    }
}
