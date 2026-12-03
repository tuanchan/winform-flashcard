#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public sealed partial class SupabaseSyncService
    {
        private readonly object _syncV2QueueLock = new();
        private int _syncV2WorkerRunning;

        private sealed class MissingSyncDependencyException : InvalidOperationException
        {
            public MissingSyncDependencyException(string message) : base(message) { }
        }

        private static bool IsMissingSyncDependency(string message) =>
            message.StartsWith("Không tìm thấy học phần local ", StringComparison.OrdinalIgnoreCase) ||
            message.StartsWith("Không tìm thấy thẻ local ", StringComparison.OrdinalIgnoreCase);

        private string EnsureSyncV2DeviceId()
        {
            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                if (string.IsNullOrWhiteSpace(settings.DeviceId))
                {
                    settings.DeviceId = Guid.NewGuid().ToString();
                    SettingsService.Save(settings);
                }
                return settings.DeviceId;
            }
        }

        private void EnqueueSyncV2Mutation(SyncMutation mutation, bool coalesce = true)
        {
            if (mutation == null || string.IsNullOrWhiteSpace(mutation.Table) ||
                string.IsNullOrWhiteSpace(mutation.EntityId))
                return;

            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                settings.Auth ??= new AuthAppSettings();
                settings.Auth.PendingMutations ??= new List<SyncMutation>();
                if (coalesce)
                {
                    settings.Auth.PendingMutations.RemoveAll(item =>
                        string.Equals(item.Table, mutation.Table, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(item.EntityId, mutation.EntityId, StringComparison.OrdinalIgnoreCase));
                }
                settings.Auth.PendingMutations.Add(mutation);
                SettingsService.Save(settings);
            }
            _ = ProcessPendingSyncV2MutationsAsync();
        }

        private static string ComputeHash(params object?[] values)
        {
            var text = string.Join("\u001f", values.Select(value => value?.ToString() ?? ""));
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        }

        private static string CourseHash(CardSet course) => ComputeHash(
            course.Title, course.Description, course.Language, course.LanguageCode,
            course.TopicId, course.VocabCount, course.IsFavorite, course.IsArchived);

        private static string CardHash(CardItem card) => ComputeHash(
            card.Term, card.Definition, card.Pinyin, card.IsStarred, card.Position, card.IsHidden);

        private SyncMutation BuildTopicMutation(Topic topic, string operation = "upsert")
        {
            return new SyncMutation
            {
                Table = "topics",
                EntityId = topic.Id,
                RemoteId = topic.ServerId,
                Operation = operation,
                MutationId = Guid.NewGuid().ToString(),
                BaseRevision = topic.Revision,
                PayloadJson = operation == "delete"
                    ? JsonSerializer.Serialize(new { deleted_at = DateTime.UtcNow.ToString("O") })
                    : JsonSerializer.Serialize(new
                    {
                        name = topic.Title,
                        created_at = topic.CreatedAt.ToUniversalTime().ToString("O"),
                        deleted_at = (string?)null
                    })
            };
        }

        private SyncMutation BuildCourseMutation(CardSet course, string operation = "upsert")
        {
            return new SyncMutation
            {
                Table = "courses",
                EntityId = course.Id,
                RemoteId = course.ServerId,
                Operation = operation,
                MutationId = Guid.NewGuid().ToString(),
                BaseRevision = course.Revision,
                PayloadJson = operation == "delete"
                    ? JsonSerializer.Serialize(new { deleted_at = DateTime.UtcNow.ToString("O") })
                    : JsonSerializer.Serialize(new
                    {
                        topic_local_id = course.TopicId,
                        title = course.Title,
                        description = course.Description ?? "",
                        language_name = course.Language ?? "",
                        language_code = course.LanguageCode ?? "",
                        card_count = Math.Max(0, course.VocabCount),
                        is_favorite = course.IsFavorite,
                        is_archived = course.IsArchived,
                        created_at = course.CreatedAt.ToUniversalTime().ToString("O"),
                        deleted_at = (string?)null
                    })
            };
        }

        private SyncMutation BuildCardMutation(CardSet course, CardItem card, string operation = "upsert")
        {
            var index = course.Items?.FindIndex(item => item.Id == card.Id) ?? -1;
            if (index >= 0) card.Position = index;
            return new SyncMutation
            {
                Table = "cards",
                EntityId = card.Id,
                RemoteId = Guid.TryParse(card.Id, out _) ? card.Id : null,
                Operation = operation,
                MutationId = Guid.NewGuid().ToString(),
                BaseRevision = card.Revision,
                PayloadJson = operation == "delete"
                    ? JsonSerializer.Serialize(new { deleted_at = DateTime.UtcNow.ToString("O") })
                    : JsonSerializer.Serialize(new
                    {
                        course_local_id = course.Id,
                        course_remote_id = course.ServerId,
                        term = card.Term,
                        definition = card.Definition,
                        pronunciation = card.Pinyin,
                        raw_text = string.IsNullOrWhiteSpace(card.Pinyin)
                            ? $"{card.Term}\t{card.Definition}"
                            : $"{card.Term}\t{card.Definition}\t{card.Pinyin}",
                        position = Math.Max(0, card.Position),
                        is_favorite = card.IsStarred,
                        is_hidden = card.IsHidden,
                        created_at = course.CreatedAt.ToUniversalTime().ToString("O"),
                        deleted_at = (string?)null
                    })
            };
        }

        public Task PushTopicMutationAsync(Topic topic)
        {
            EnqueueSyncV2Mutation(BuildTopicMutation(topic));
            return ProcessPendingSyncV2MutationsAsync();
        }

        public Task PushCourseMutationAsync(CardSet course)
        {
            EnqueueSyncV2Mutation(BuildCourseMutation(course));
            return ProcessPendingSyncV2MutationsAsync();
        }

        public Task PushCardMutationAsync(CardSet course, CardItem card)
        {
            EnqueueSyncV2Mutation(BuildCardMutation(course, card));
            return ProcessPendingSyncV2MutationsAsync();
        }

        public Task PushReviewMutationAsync(
            CardSet course,
            CardItem card,
            FlashcardReviewResult result,
            DateTime reviewedAt)
        {
            NotifyLocalReview(course, card, result, reviewedAt);
            return ProcessPendingSyncV2MutationsAsync();
        }

        public void NotifyLocalCourseAndCardsSaved(CardSet course)
        {
            if (course == null || !IsLoggedIn || IsApplyingRemote)
                return;

            var courseHash = CourseHash(course);
            if (!string.Equals(course.LastSyncedHash, courseHash, StringComparison.Ordinal))
                EnqueueSyncV2Mutation(BuildCourseMutation(course));

            course.Items ??= CardSetStorage.LoadVocabularyItems(course);
            for (var position = 0; position < course.Items.Count; position++)
            {
                var card = course.Items[position];
                card.Position = position;
                if (string.IsNullOrWhiteSpace(card.Id)) card.Id = Guid.NewGuid().ToString();
                var cardHash = CardHash(card);
                if (!string.Equals(card.LastSyncedHash, cardHash, StringComparison.Ordinal))
                    EnqueueSyncV2Mutation(BuildCardMutation(course, card));
            }
        }

        public void NotifyLocalReview(
            CardSet course,
            CardItem card,
            FlashcardReviewResult result,
            DateTime reviewedAt)
        {
            if (course == null || card == null || !IsLoggedIn || IsApplyingRemote)
                return;
            var mutation = new SyncMutation
            {
                Table = "review_states",
                EntityId = $"{card.Id}:{Guid.NewGuid()}",
                Operation = "review",
                MutationId = Guid.NewGuid().ToString(),
                BaseRevision = card.SrsRevision,
                PayloadJson = JsonSerializer.Serialize(new
                {
                    course_local_id = course.Id,
                    course_remote_id = course.ServerId,
                    card_local_id = card.Id,
                    rating = result.ToString(),
                    reviewed_at = reviewedAt.ToUniversalTime().ToString("O")
                })
            };
            EnqueueSyncV2Mutation(mutation, coalesce: false);
        }

        public void NotifyLocalCardDeleted(CardSet course, CardItem card)
        {
            if (course == null || card == null || !IsLoggedIn || IsApplyingRemote)
                return;
            EnqueueSyncV2Mutation(BuildCardMutation(course, card, "delete"));
        }

        public async Task ProcessPendingSyncV2MutationsAsync()
        {
            if (!IsLoggedIn || IsApplyingRemote || IsSyncing ||
                Interlocked.Exchange(ref _syncV2WorkerRunning, 1) != 0)
                return;

            await _mutationGate.WaitAsync();
            try
            {
                await EnsureValidTokenAsync();
                while (IsLoggedIn && !IsApplyingRemote && !IsSyncing)
                {
                    SyncMutation? mutation;
                    lock (_syncV2QueueLock)
                    {
                        var settings = SettingsService.Load();
                        mutation = settings.Auth?.PendingMutations?
                            .Where(item => item.NextAttemptAtUtc <= DateTime.UtcNow)
                            .OrderBy(item => SyncV2TableOrder(item.Table))
                            .ThenBy(item => item.CreatedAtUtc)
                            .FirstOrDefault();
                    }
                    if (mutation == null) break;

                    try
                    {
                        await ApplySyncV2MutationAsync(mutation);
                        RemoveSyncV2Mutation(mutation.MutationId);
                    }
                    catch (Exception ex)
                    {
                        if (ex.Message.Contains("sync conflict", StringComparison.OrdinalIgnoreCase))
                        {
                            if (mutation.Operation == "review" &&
                                await TryRebaseSyncV2MutationAsync(mutation, ex.Message))
                                continue;
                            HoldSyncV2Conflict(mutation, ex.Message);
                            continue;
                        }
                        FailSyncV2Mutation(mutation, ex);
                    }
                }
            }
            finally
            {
                _mutationGate.Release();
                Interlocked.Exchange(ref _syncV2WorkerRunning, 0);
            }
        }

        private static int SyncV2TableOrder(string table) => table switch
        {
            "topics" => 0,
            "courses" => 1,
            "cards" => 2,
            "review_states" => 3,
            _ => 99
        };

        private async Task ApplySyncV2MutationAsync(SyncMutation mutation)
        {
            var deviceId = EnsureSyncV2DeviceId();
            if (mutation.Operation == "review")
            {
                using var payloadDoc = JsonDocument.Parse(mutation.PayloadJson);
                var payload = payloadDoc.RootElement;
                var courseLocalId = payload.GetProperty("course_local_id").GetString() ?? "";
                var cardLocalId = payload.GetProperty("card_local_id").GetString() ?? "";
                var courseRemoteId = payload.TryGetProperty("course_remote_id", out var remoteCourse) ? remoteCourse.GetString() : null;
                var course = FindLocalCourse(courseLocalId, cardLocalId, courseRemoteId)
                    ?? throw new MissingSyncDependencyException($"Không tìm thấy học phần local {courseLocalId}.");
                var card = CardSetStorage.LoadVocabularyItems(course).FirstOrDefault(item =>
                    string.Equals(item.Id, cardLocalId, StringComparison.OrdinalIgnoreCase))
                    ?? throw new MissingSyncDependencyException($"Không tìm thấy thẻ local {cardLocalId}.");
                await EnsureCourseAndCardRemoteAsync(course, card);

                var rpcBody = JsonSerializer.Serialize(new
                {
                    p_card_id = card.Id,
                    p_rating = payload.GetProperty("rating").GetString(),
                    p_reviewed_at = payload.GetProperty("reviewed_at").GetString(),
                    p_mutation_id = mutation.MutationId,
                    p_device_id = deviceId,
                    p_base_revision = mutation.BaseRevision
                });
                using var response = await SendRequestAsync(
                    HttpMethod.Post, "/rest/v1/rpc/apply_srs_review_v2", rpcBody);
                var content = await response.Content.ReadAsStringAsync();
                if (!response.IsSuccessStatusCode)
                    throw new InvalidOperationException(ParseSyncV2Error(response.StatusCode, content));
                ApplyReviewRpcResponse(course, card, content);
                return;
            }

            if (mutation.Operation == "delete" && string.IsNullOrWhiteSpace(mutation.RemoteId))
                return;

            using var document = JsonDocument.Parse(mutation.PayloadJson);
            var cleanPayload = JsonSerializer.Deserialize<Dictionary<string, object?>>(mutation.PayloadJson)
                               ?? new Dictionary<string, object?>();
            if (mutation.Table == "courses" && mutation.Operation != "delete")
            {
                var topicLocalId = document.RootElement.TryGetProperty("topic_local_id", out var topicId)
                    ? topicId.GetString() : null;
                cleanPayload.Remove("topic_local_id");
                cleanPayload["topic_id"] = await EnsureTopicRemoteAsync(topicLocalId);
            }
            else if (mutation.Table == "cards" && mutation.Operation != "delete")
            {
                var courseLocalId = document.RootElement.TryGetProperty("course_local_id", out var courseId)
                    ? courseId.GetString() ?? "" : "";
                cleanPayload.Remove("course_local_id");
                var courseRemoteId = document.RootElement.TryGetProperty("course_remote_id", out var remoteCourse) ? remoteCourse.GetString() : null;
                cleanPayload.Remove("course_remote_id");
                var course = FindLocalCourse(courseLocalId, mutation.EntityId, courseRemoteId)
                    ?? throw new MissingSyncDependencyException($"Không tìm thấy học phần local {courseLocalId}.");
                cleanPayload["course_id"] = await EnsureCourseRemoteAsync(course);
            }

            var body = JsonSerializer.Serialize(new
            {
                p_table = mutation.Table,
                p_entity_id = string.IsNullOrWhiteSpace(mutation.RemoteId) ? null : mutation.RemoteId,
                p_operation = mutation.Operation,
                p_payload = cleanPayload,
                p_mutation_id = mutation.MutationId,
                p_device_id = deviceId,
                p_base_revision = mutation.BaseRevision
            });
            using var rpcResponse = await SendRequestAsync(
                HttpMethod.Post, "/rest/v1/rpc/apply_sync_v2_mutation", body);
            var rpcContent = await rpcResponse.Content.ReadAsStringAsync();
            if (!rpcResponse.IsSuccessStatusCode)
                throw new InvalidOperationException(ParseSyncV2Error(rpcResponse.StatusCode, rpcContent));
            ApplyMutationRpcResponse(mutation, rpcContent);
        }

        private async Task<string?> EnsureTopicRemoteAsync(string? localTopicId)
        {
            if (string.IsNullOrWhiteSpace(localTopicId)) return null;
            var topic = TopicStorage.LoadAllTopics().FirstOrDefault(item =>
                string.Equals(item.Id, localTopicId, StringComparison.OrdinalIgnoreCase));
            if (topic == null) return null;
            if (!string.IsNullOrWhiteSpace(topic.ServerId)) return topic.ServerId;
            var dependency = BuildTopicMutation(topic);
            await ApplySyncV2MutationAsync(dependency);
            return topic.ServerId;
        }

        private async Task<string> EnsureCourseRemoteAsync(CardSet course)
        {
            if (!string.IsNullOrWhiteSpace(course.ServerId)) return course.ServerId;
            var dependency = BuildCourseMutation(course);
            await ApplySyncV2MutationAsync(dependency);
            if (string.IsNullOrWhiteSpace(course.ServerId))
                throw new InvalidOperationException("Server không trả ID học phần.");
            return course.ServerId;
        }

        private async Task EnsureCourseAndCardRemoteAsync(CardSet course, CardItem card)
        {
            await EnsureCourseRemoteAsync(course);
            if (card.Revision > 0)
                return;
            if (Guid.TryParse(card.Id, out _))
            {
                // A GUID can still be local-only. A missing card dependency is
                // created idempotently with base_revision=0 before its review.
                using var check = await SendRequestAsync(HttpMethod.Get,
                    $"/rest/v1/cards?id=eq.{Uri.EscapeDataString(card.Id)}&select=id");
                if (check.IsSuccessStatusCode)
                {
                    var json = await check.Content.ReadAsStringAsync();
                    if (json != "[]") return;
                }
            }
            await ApplySyncV2MutationAsync(BuildCardMutation(course, card));
        }

        private CardSet? FindLocalCourse(string localId, string? cardId = null, string? remoteId = null)
        {
            var courses = CardSetStorage.LoadAllSetsSafe();
            var direct = courses.FirstOrDefault(course =>
                string.Equals(course.Id, localId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(course.FolderName, localId, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(remoteId) && string.Equals(course.ServerId, remoteId, StringComparison.OrdinalIgnoreCase)));
            if (direct != null) return direct;
            // A pull can replace the old folder-based ID with a server UUID.
            // Rebind only by a stable card UUID inside this account's cache.
            if (Guid.TryParse(cardId, out _))
            {
                var matches = courses.Where(course => CardSetStorage.LoadVocabularyItems(course)
                    .Any(card => string.Equals(card.Id, cardId, StringComparison.OrdinalIgnoreCase))).Take(2).ToList();
                if (matches.Count == 1) return matches[0];
            }
            return null;
        }

        private void ApplyMutationRpcResponse(SyncMutation mutation, string content)
        {
            using var doc = JsonDocument.Parse(content);
            if (!doc.RootElement.TryGetProperty("row", out var row) || row.ValueKind != JsonValueKind.Object)
                return;
            var remoteId = row.TryGetProperty("id", out var id) ? id.GetString() : mutation.RemoteId;
            var revision = row.TryGetProperty("revision", out var rev) ? rev.GetInt64() : mutation.BaseRevision;
            var lastDeviceId = row.TryGetProperty("last_device_id", out var dev) ? dev.GetString() : null;
            var lastMutationId = row.TryGetProperty("last_mutation_id", out var mut) ? mut.GetString() : null;

            Interlocked.Increment(ref _remoteApplyDepth);
            try
            {
                if (mutation.Table == "topics")
                {
                    var topic = TopicStorage.LoadAllTopics().FirstOrDefault(item =>
                        string.Equals(item.Id, mutation.EntityId, StringComparison.OrdinalIgnoreCase));
                    if (topic == null || mutation.Operation == "delete") return;
                    topic.ServerId = remoteId;
                    topic.Revision = revision;
                    topic.LastDeviceId = lastDeviceId;
                    topic.LastMutationId = lastMutationId;
                    topic.LastSyncedHash = ComputeHash(topic.Title);
                    TopicStorage.SaveTopic(topic);
                }
                else if (mutation.Table == "courses")
                {
                    var course = FindLocalCourse(mutation.EntityId);
                    if (course == null || mutation.Operation == "delete") return;
                    course.ServerId = remoteId;
                    course.Revision = revision;
                    course.LastDeviceId = lastDeviceId;
                    course.LastMutationId = lastMutationId;
                    course.LastSyncedHash = CourseHash(course);
                    CardSetStorage.SaveSetJson(course);
                }
                else if (mutation.Table == "cards")
                {
                    foreach (var course in CardSetStorage.LoadAllSetsSafe())
                    {
                        var cards = CardSetStorage.LoadVocabularyItems(course);
                        var card = cards.FirstOrDefault(item =>
                            string.Equals(item.Id, mutation.EntityId, StringComparison.OrdinalIgnoreCase));
                        if (card == null || mutation.Operation == "delete") continue;
                        card.Id = remoteId ?? card.Id;
                        card.Position = row.TryGetProperty("position", out var position)
                            ? position.GetInt32() : card.Position;
                        card.Revision = revision;
                        card.LastDeviceId = lastDeviceId;
                        card.LastMutationId = lastMutationId;
                        card.LastSyncedHash = CardHash(card);
                        course.Items = cards;
                        CardSetStorage.SaveSetJson(course);
                        break;
                    }
                }
            }
            finally
            {
                Interlocked.Decrement(ref _remoteApplyDepth);
            }
        }

        private void ApplyReviewRpcResponse(CardSet course, CardItem card, string content)
        {
            using var doc = JsonDocument.Parse(content);
            if (!doc.RootElement.TryGetProperty("row", out var row) || row.ValueKind != JsonValueKind.Object)
                return;
            card.SrsLevel = row.TryGetProperty("level", out var level) ? level.GetInt32() : 0;
            card.SrsReviewCount = row.TryGetProperty("repetition_count", out var count) ? count.GetInt32() : 0;
            card.SrsLapseCount = row.TryGetProperty("wrong_count", out var wrong) ? wrong.GetInt32() : 0;
            card.SrsCorrectCount = row.TryGetProperty("correct_count", out var correct) ? correct.GetInt32() : 0;
            card.SrsIntervalDays = row.TryGetProperty("interval_days", out var interval) ? interval.GetInt32() : 0;
            card.SrsEaseFactor = row.TryGetProperty("ease_factor", out var ease) ? ease.GetDouble() : 2.5;
            card.SrsDueDate = row.TryGetProperty("next_review_at", out var due) ? due.GetString() : null;
            card.SrsLastReviewedAt = row.TryGetProperty("last_reviewed_at", out var reviewed) ? reviewed.GetString() : null;
            card.SrsRevision = row.TryGetProperty("revision", out var revision) ? revision.GetInt64() : card.SrsRevision;
            card.SrsLastDeviceId = row.TryGetProperty("last_device_id", out var device) ? device.GetString() : null;
            card.SrsLastMutationId = row.TryGetProperty("last_mutation_id", out var mutation) ? mutation.GetString() : null;
            Interlocked.Increment(ref _remoteApplyDepth);
            try
            {
                var cards = CardSetStorage.LoadVocabularyItems(course);
                var stored = cards.FirstOrDefault(item => string.Equals(item.Id, card.Id, StringComparison.OrdinalIgnoreCase));
                if (stored != null) SpacedRepetitionService.CopySrs(card, stored);
                course.Items = cards;
                CardSetStorage.SaveSetJson(course);
            }
            finally
            {
                Interlocked.Decrement(ref _remoteApplyDepth);
            }
        }

        private static string ParseSyncV2Error(HttpStatusCode status, string content)
        {
            try
            {
                using var doc = JsonDocument.Parse(content);
                if (doc.RootElement.TryGetProperty("message", out var message))
                    return message.GetString() ?? $"Sync v2 HTTP {(int)status}";
            }
            catch { }
            return $"Sync v2 HTTP {(int)status}: {content}";
        }

        private void RemoveSyncV2Mutation(string mutationId)
        {
            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                settings.Auth?.PendingMutations?.RemoveAll(item =>
                    string.Equals(item.MutationId, mutationId, StringComparison.OrdinalIgnoreCase));
                SettingsService.Save(settings);
            }
        }

        private void FailSyncV2Mutation(SyncMutation mutation, Exception error)
        {
            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                settings.Auth ??= new AuthAppSettings();
                var current = settings.Auth.PendingMutations.FirstOrDefault(item =>
                    string.Equals(item.MutationId, mutation.MutationId, StringComparison.OrdinalIgnoreCase));
                if (current == null) return;
                if (error is MissingSyncDependencyException || IsMissingSyncDependency(error.Message))
                {
                    var firstFailure = current.LastError != error.Message;
                    current.LastError = error.Message;
                    current.NextAttemptAtUtc = DateTime.UtcNow.AddMinutes(1);
                    SettingsService.Save(settings);
                    if (firstFailure) ServerLogService.Log($"Sync v2: giữ mutation {current.Table}/{current.EntityId}, chờ dữ liệu phụ thuộc; không tạo lại học phần đã mất.");
                    return;
                }
                current.Attempts++;
                current.LastError = error.Message;
                current.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(
                    Math.Min(300, Math.Pow(2, current.Attempts)));
                if (current.Attempts >= 8 && !IsTransientSyncV2Failure(error.Message))
                {
                    settings.Auth.PendingMutations.Remove(current);
                    settings.Auth.DeadLetterMutations.Add(current);
                    ServerLogService.Log($"Sync v2 dead-letter: {current.Table}/{current.EntityId}, lỗi: {current.LastError}");
                    LiveMutationFailed?.Invoke(current.LastError);
                }
                SettingsService.Save(settings);
            }
        }

        private static bool IsTransientSyncV2Failure(string message)
        {
            var text = (message ?? "").ToLowerInvariant();
            return new[] { "no such host", "host lookup", "socket", "connection", "timed out",
                "timeout", "temporarily", "http 408", "http 429", "http 500", "http 502",
                "http 503", "http 504", "http 520", "http 521", "http 522", "http 523",
                "http 524", "schema cache" }.Any(text.Contains);
        }

        private void ReviveTransientSyncV2Failures()
        {
            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                var auth = settings.Auth;
                if (auth == null) return;
                var resolved = auth.DeadLetterMutations.Where(item =>
                    item.Operation != "review" &&
                    item.LastError.StartsWith("sync conflict", StringComparison.OrdinalIgnoreCase)).ToList();
                foreach (var item in resolved)
                {
                    item.LastError = "resolved-remote-wins: " + item.LastError;
                    auth.AccountCursors.Remove(item.Table);
                    auth.AccountDirtyTables.Add(item.Table);
                }
                var retryable = auth.DeadLetterMutations
                    .Where(item => IsTransientSyncV2Failure(item.LastError) || IsMissingSyncDependency(item.LastError)).ToList();
                foreach (var item in retryable)
                {
                    auth.DeadLetterMutations.Remove(item);
                    if (auth.PendingMutations.Any(pending => pending.MutationId == item.MutationId)) continue;
                    item.Attempts = 0;
                    item.NextAttemptAtUtc = DateTime.UtcNow;
                    auth.PendingMutations.Add(item);
                }
                if (retryable.Count > 0 || resolved.Count > 0) SettingsService.Save(settings);
            }
        }

        private void HoldSyncV2Conflict(SyncMutation mutation, string error)
        {
            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                settings.Auth ??= new AuthAppSettings();
                var current = settings.Auth.PendingMutations.FirstOrDefault(item =>
                    string.Equals(item.MutationId, mutation.MutationId, StringComparison.OrdinalIgnoreCase));
                if (current == null) return;
                settings.Auth.PendingMutations.Remove(current);
                current.LastError = "resolved-remote-wins: " + error;
                settings.Auth.DeadLetterMutations.Add(current);
                settings.Auth.AccountCursors.Remove(current.Table);
                settings.Auth.AccountDirtyTables.Add(current.Table);
                SettingsService.Save(settings);
            }
            var message = $"Conflict {mutation.Table}/{mutation.EntityId}: tự nhận bản server; payload local đã được lưu trong lịch sử xung đột.";
            ServerLogService.Log(message);
        }

        private async Task<bool> TryRebaseSyncV2MutationAsync(SyncMutation mutation, string error)
        {
            string path;
            if (mutation.Operation == "review")
            {
                using var payloadDoc = JsonDocument.Parse(mutation.PayloadJson);
                var cardLocalId = payloadDoc.RootElement.GetProperty("card_local_id").GetString() ?? "";
                var courseLocalId = payloadDoc.RootElement.GetProperty("course_local_id").GetString() ?? "";
                var courseRemoteId = payloadDoc.RootElement.TryGetProperty("course_remote_id", out var remoteCourse) ? remoteCourse.GetString() : null;
                var course = FindLocalCourse(courseLocalId, cardLocalId, courseRemoteId);
                var card = course == null
                    ? null
                    : CardSetStorage.LoadVocabularyItems(course).FirstOrDefault(item =>
                        string.Equals(item.Id, cardLocalId, StringComparison.OrdinalIgnoreCase));
                if (course == null || card == null) return false;
                await EnsureCourseAndCardRemoteAsync(course, card);
                path = $"/rest/v1/review_states?card_id=eq.{Uri.EscapeDataString(card.Id)}&select=revision";
            }
            else
            {
                if (string.IsNullOrWhiteSpace(mutation.RemoteId)) return false;
                path = $"/rest/v1/{mutation.Table}?id=eq.{Uri.EscapeDataString(mutation.RemoteId)}&select=id,revision,last_device_id,last_mutation_id";
            }

            using var response = await SendRequestAsync(HttpMethod.Get, path);
            if (!response.IsSuccessStatusCode) return false;
            var content = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Array) return false;
            var nextRevision = 0L;
            if (doc.RootElement.GetArrayLength() > 0 &&
                doc.RootElement[0].TryGetProperty("revision", out var revision))
                nextRevision = revision.GetInt64();

            lock (_syncV2QueueLock)
            {
                var settings = SettingsService.Load();
                var current = settings.Auth?.PendingMutations?.FirstOrDefault(item =>
                    string.Equals(item.MutationId, mutation.MutationId, StringComparison.OrdinalIgnoreCase));
                if (current == null) return false;
                current.BaseRevision = nextRevision;
                current.MutationId = Guid.NewGuid().ToString();
                current.Attempts = 0;
                current.LastError = $"Đã phát hiện conflict và rebase: {error}";
                current.NextAttemptAtUtc = DateTime.UtcNow;
                SettingsService.Save(settings);
            }
            ServerLogService.Log($"Sync v2 conflict: đã pull revision mới và rebase {mutation.Table}/{mutation.EntityId}.");
            LiveMutationFailed?.Invoke($"Dữ liệu {mutation.Table}/{mutation.EntityId} vừa bị sửa trên thiết bị khác; đã rebase thay đổi local.");
            return true;
        }
    }
}
