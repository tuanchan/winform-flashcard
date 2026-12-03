#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using TocflQuiz.Models;

namespace TocflQuiz.Services
{
    public sealed partial class SupabaseSyncService
    {
        private static readonly string[] RealtimeTables =
        {
            "topics", "courses", "cards", "review_states", "card_examples"
        };

        private readonly object _realtimeLock = new();
        private CancellationTokenSource? _realtimeCts;
        private Task? _realtimeTask;
        private int _remoteRefreshScheduled;

        private sealed class PendingRealtimeChange
        {
            public string Table { get; }
            public string Type { get; }
            public string? Id { get; }
            public string? CardId { get; }
            public string OwnerId { get; }
            public JsonElement Record { get; }
            public JsonElement OldRecord { get; }
            public int Attempts { get; set; }
            public DateTime NextAttemptAtUtc { get; set; } = DateTime.UtcNow;
            public string Key => $"{Table}:{Id ?? CardId ?? "missing"}";

            public PendingRealtimeChange(
                string table,
                string type,
                string? id,
                string? cardId,
                JsonElement record,
                JsonElement oldRecord)
            {
                Table = table;
                Type = type;
                Id = id;
                CardId = cardId;
                Record = record.ValueKind == JsonValueKind.Undefined ? default : record.Clone();
                OldRecord = oldRecord.ValueKind == JsonValueKind.Undefined ? default : oldRecord.Clone();
                OwnerId = Source.ValueKind == JsonValueKind.Object && Source.TryGetProperty("owner_id", out var owner)
                    ? owner.GetString() ?? "" : SettingsService.Load().Auth.UserId;
            }

            public JsonElement Source => Record.ValueKind == JsonValueKind.Object ? Record : OldRecord;
        }

        private readonly Dictionary<string, PendingRealtimeChange> _pendingChanges =
            new(StringComparer.OrdinalIgnoreCase);

        private sealed class RealtimeReconnectException : Exception
        {
            public RealtimeReconnectException(string message) : base(message) { }
        }

        /// <summary>Starts one authenticated Supabase Realtime connection for course data.</summary>
        public Task StartRealtimeAsync()
        {
            if (!IsLoggedIn) return Task.CompletedTask;

            lock (_realtimeLock)
            {
                if (_realtimeTask != null && !_realtimeTask.IsCompleted)
                    return Task.CompletedTask;

                _realtimeCts?.Cancel();
                _realtimeCts?.Dispose();
                _realtimeCts = new CancellationTokenSource();
                var realtimeToken = _realtimeCts.Token;
                _realtimeTask = Task.Run(() => RunRealtimeLoopAsync(realtimeToken));
            }

            _ = PullAccountChangesAsync();
            return Task.CompletedTask;
        }

        public void StopRealtime()
        {
            lock (_realtimeLock)
            {
                _realtimeCts?.Cancel();
                _realtimeCts?.Dispose();
                _realtimeCts = null;
                _realtimeTask = null;
                _pendingChanges.Clear();
            }
        }

        private async Task RunRealtimeLoopAsync(CancellationToken cancellationToken)
        {
            while (!cancellationToken.IsCancellationRequested && IsLoggedIn)
            {
                try
                {
                    await EnsureValidTokenAsync();
                    var auth = SettingsService.Load().Auth;
                    if (auth == null || string.IsNullOrWhiteSpace(auth.UserId) || string.IsNullOrWhiteSpace(auth.AccessToken))
                        return;

                    ServerLogService.Log("Realtime: Đang kết nối tới Supabase Realtime WebSocket...");
                    using var socket = new ClientWebSocket();
                    var endpoint = new Uri($"wss://ikmiqdviqgormlzxwfbk.supabase.co/realtime/v1/websocket?apikey={Uri.EscapeDataString(AnonKey)}&vsn=1.0.0");
                    await socket.ConnectAsync(endpoint, cancellationToken);
                    ServerLogService.Log("Realtime: Kết nối thành công tới Supabase Realtime WebSocket.");

                    const string topic = "realtime:flashcards-sync";
                    const string joinRef = "1";
                    var postgresChanges = new List<Dictionary<string, object?>>();
                    foreach (var table in RealtimeTables)
                    {
                        postgresChanges.Add(new Dictionary<string, object?>
                        {
                            ["event"] = "*",
                            ["schema"] = "public",
                            ["table"] = table,
                            ["filter"] = $"owner_id=eq.{auth.UserId}"
                        });
                    }

                    var join = new
                    {
                        topic,
                        @event = "phx_join",
                        payload = new
                        {
                            config = new
                            {
                                broadcast = new { ack = false, self = false, replication_ready = true },
                                presence = new { enabled = false },
                                postgres_changes = postgresChanges,
                                @private = false
                            },
                            access_token = auth.AccessToken
                        },
                        @ref = joinRef,
                        join_ref = joinRef
                    };
                    ServerLogService.Log("Realtime: Đăng ký lắng nghe thay đổi các bảng (topics, courses, cards, review_states)...");
                    await SendRealtimeAsync(socket, join, cancellationToken);
                    // Receive the join reply immediately; downloads run on
                    // their own serialized worker and cannot block heartbeats.

                    using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var heartbeat = SendRealtimeHeartbeatsAsync(
                        socket,
                        topic,
                        joinRef,
                        heartbeatCts.Token);
                    try
                    {
                        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
                        {
                            var message = await ReceiveRealtimeTextAsync(socket, cancellationToken);
                            if (message == null) break;
                            HandleRealtimeMessage(message);
                        }
                    }
                    finally
                    {
                        heartbeatCts.Cancel();
                        try { await heartbeat; } catch (OperationCanceledException) { }
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    ServerLogService.Log("Realtime: Dừng kết nối Realtime.");
                    return;
                }
                catch (Exception ex)
                {
                    ServerLogService.Log($"Realtime LỖI: Mất kết nối. Thử lại sau 5 giây... Chi tiết: {ex.Message}");
                    Debug.WriteLine($"Supabase Realtime disconnected: {ex.Message}");
                }

                try { await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken); }
                catch (OperationCanceledException) { return; }
            }
        }

        private static async Task SendRealtimeAsync(ClientWebSocket socket, object payload, CancellationToken cancellationToken)
        {
            var json = JsonSerializer.Serialize(payload);
            var bytes = Encoding.UTF8.GetBytes(json);
            await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, cancellationToken);
        }

        private static async Task<string?> ReceiveRealtimeTextAsync(ClientWebSocket socket, CancellationToken cancellationToken)
        {
            var buffer = new byte[8192];
            using var stream = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close) return null;
                if (result.MessageType != WebSocketMessageType.Text) continue;

                stream.Write(buffer, 0, result.Count);
                if (result.EndOfMessage) return Encoding.UTF8.GetString(stream.ToArray());
            }
        }

        private async Task SendRealtimeHeartbeatsAsync(
            ClientWebSocket socket,
            string topic,
            string joinRef,
            CancellationToken cancellationToken)
        {
            var reference = 2;
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken);
                if (socket.State != WebSocketState.Open) return;

                // Heartbeats keep the socket alive but do not refresh the JWT
                // authorizing postgres_changes on the joined channel.
                await EnsureValidTokenAsync();
                var auth = SettingsService.Load().Auth;
                if (auth == null || string.IsNullOrWhiteSpace(auth.AccessToken))
                    throw new RealtimeReconnectException(
                        "Phiên đăng nhập Realtime không còn access token.");

                await SendRealtimeAsync(socket, new
                {
                    topic,
                    @event = "access_token",
                    payload = new { access_token = auth.AccessToken },
                    @ref = Interlocked.Increment(ref reference),
                    join_ref = joinRef
                }, cancellationToken);
                await SendRealtimeAsync(socket, new
                {
                    topic = "phoenix",
                    @event = "heartbeat",
                    payload = new { },
                    @ref = Interlocked.Increment(ref reference)
                }, cancellationToken);
            }
        }

        private void HandleRealtimeMessage(string message)
        {
            try
            {
                using var doc = JsonDocument.Parse(message);
                var root = doc.RootElement;
                if (!root.TryGetProperty("event", out var eventProperty))
                    return;
                var eventName = eventProperty.GetString() ?? "";

                if (eventName == "phx_error" || eventName == "phx_close")
                {
                    throw new RealtimeReconnectException(
                        $"Kênh Supabase gửi {eventName}; cần kết nối lại.");
                }

                if (eventName == "system" &&
                    root.TryGetProperty("payload", out var systemPayload) &&
                    systemPayload.TryGetProperty("status", out var systemStatus) &&
                    string.Equals(systemStatus.GetString(), "error", StringComparison.OrdinalIgnoreCase))
                {
                    var reason = systemPayload.TryGetProperty("message", out var systemMessage)
                        ? systemMessage.GetString()
                        : "system error";
                    throw new RealtimeReconnectException(
                        $"Supabase Realtime system error: {reason}");
                }

                if (eventName == "phx_reply" &&
                    root.TryGetProperty("payload", out var replyPayload))
                {
                    var status = replyPayload.TryGetProperty("status", out var statusValue)
                        ? statusValue.GetString()
                        : "";
                    if (string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
                    {
                        var reason = "channel join failed";
                        if (replyPayload.TryGetProperty("response", out var response) &&
                            response.ValueKind == JsonValueKind.Object &&
                            response.TryGetProperty("reason", out var reasonValue))
                            reason = reasonValue.GetString() ?? reason;
                        throw new RealtimeReconnectException(
                            $"Supabase Realtime từ chối channel: {reason}");
                    }
                    if (string.Equals(status, "ok", StringComparison.OrdinalIgnoreCase) &&
                        root.TryGetProperty("ref", out var replyRef) && replyRef.ToString() == "1")
                        _ = PullAccountChangesAsync();
                    return;
                }

                if (eventName != "postgres_changes") return;
                if (!root.TryGetProperty("payload", out var payload) ||
                    !payload.TryGetProperty("data", out var data) ||
                    !data.TryGetProperty("table", out var tableProperty))
                    return;

                var table = tableProperty.GetString() ?? "";
                if (Array.IndexOf(RealtimeTables, table) >= 0)
                {
                    if (data.TryGetProperty("type", out var typeProperty))
                    {
                        var type = typeProperty.GetString() ?? "";
                        data.TryGetProperty("record", out var record);
                        data.TryGetProperty("old_record", out var oldRecord);
                        var source = record.ValueKind == JsonValueKind.Object ? record : oldRecord;
                        if (source.ValueKind == JsonValueKind.Object &&
                            source.TryGetProperty("owner_id", out var rowOwner) &&
                            rowOwner.GetString() != SettingsService.Load().Auth.UserId) return;

                        string? id = null;
                        if (record.ValueKind == JsonValueKind.Object && record.TryGetProperty("id", out var idProp))
                            id = GetStringValue(idProp);
                        if (string.IsNullOrEmpty(id) && oldRecord.ValueKind == JsonValueKind.Object && oldRecord.TryGetProperty("id", out var oldIdProp))
                            id = GetStringValue(oldIdProp);

                        string? cardId = null;
                        if (record.ValueKind == JsonValueKind.Object && record.TryGetProperty("card_id", out var cardIdProp))
                            cardId = GetStringValue(cardIdProp);
                        if (string.IsNullOrEmpty(cardId) && oldRecord.ValueKind == JsonValueKind.Object && oldRecord.TryGetProperty("card_id", out var oldCardIdProp))
                            cardId = GetStringValue(oldCardIdProp);

                        ServerLogService.Log($"Realtime: Nhận thay đổi [{type}] trên bảng '{table}' (id: {id}, card_id: {cardId}) từ server.");
                        
                        lock (_realtimeLock)
                        {
                            var change = new PendingRealtimeChange(table, type, id, cardId, record, oldRecord);
                            _pendingChanges[change.Key] = change;
                        }
                        
                        _ = RefreshAfterRemoteChangeAsync();
                    }
                }
            }
            catch (RealtimeReconnectException)
            {
                throw;
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Realtime LỖI xử lý message: {ex.Message}");
            }
        }

        private sealed class RealtimeCourseBuffer
        {
            public CardSet Course { get; init; } = null!;
            public List<CardItem> Cards { get; set; } = new();
            public bool Dirty { get; set; }
        }

        private async Task RefreshAfterRemoteChangeAsync()
        {
            if (Interlocked.Exchange(ref _remoteRefreshScheduled, 1) != 0) return;
            var gateTaken = false;
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
                List<PendingRealtimeChange> due;
                lock (_realtimeLock)
                {
                    due = _pendingChanges.Values
                        .Where(change => change.NextAttemptAtUtc <= DateTime.UtcNow)
                        .OrderBy(change => SyncV2TableOrder(change.Table))
                        .ToList();
                }
                if (due.Count == 0) return;
                if (!IsLoggedIn || IsSyncing || Volatile.Read(ref _liveMutationDepth) > 0)
                {
                    ServerLogService.Log("Realtime: giữ nguyên batch vì C# đang bận; sẽ thử lại.");
                    return;
                }

                gateTaken = await _mutationGate.WaitAsync(0);
                if (!gateTaken)
                {
                    ServerLogService.Log("Realtime: mutation gate đang bận; batch vẫn nằm trong queue.");
                    return;
                }

                IsApplyingRemoteChanges = true;
                var currentOwner = SettingsService.Load().Auth.UserId;
                due.RemoveAll(change => change.OwnerId != currentOwner);
                if (due.Count == 0) return;
                var (applied, failures) = await ApplyIncrementalBatchAsync(due);
                var terminalFailures = new List<PendingRealtimeChange>();
                lock (_realtimeLock)
                {
                    foreach (var change in applied)
                    {
                        if (_pendingChanges.TryGetValue(change.Key, out var current) &&
                            ReferenceEquals(current, change))
                            _pendingChanges.Remove(change.Key);
                    }
                    foreach (var failure in failures)
                    {
                        var change = failure.Key;
                        var error = failure.Value;
                        change.Attempts++;
                        if (change.Attempts >= 8 || error is InvalidDataException)
                        {
                            if (_pendingChanges.TryGetValue(change.Key, out var current) &&
                                ReferenceEquals(current, change))
                                _pendingChanges.Remove(change.Key);
                            terminalFailures.Add(change);
                            ServerLogService.Log($"Realtime dead-letter {change.Key}: {error.Message}");
                        }
                        else
                        {
                            change.NextAttemptAtUtc = DateTime.UtcNow.AddSeconds(
                                Math.Min(60, Math.Pow(2, change.Attempts)));
                            ServerLogService.Log($"Realtime retry {change.Key} lần {change.Attempts}: {error.Message}");
                        }
                    }
                }
                // A live event (or failed row) never advances a pull checkpoint.
                if (applied.Count > 0)
                {
                    ServerLogService.Log($"Realtime: đã commit {applied.Count} thay đổi local từ payload.");
                    RemoteDataChanged?.Invoke();
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Realtime lỗi áp dụng batch: {ex.Message}");
                Debug.WriteLine(ex);
            }
            finally
            {
                IsApplyingRemoteChanges = false;
                if (gateTaken) _mutationGate.Release();
                Interlocked.Exchange(ref _remoteRefreshScheduled, 0);
                DateTime? next = null;
                lock (_realtimeLock)
                {
                    if (_pendingChanges.Count > 0)
                        next = _pendingChanges.Values.Min(change => change.NextAttemptAtUtc);
                }
                if (next.HasValue) _ = ScheduleRealtimeRetryAsync(next.Value);
            }
        }

        private async Task ScheduleRealtimeRetryAsync(DateTime nextAttemptAtUtc)
        {
            var delay = nextAttemptAtUtc - DateTime.UtcNow;
            if (delay < TimeSpan.FromMilliseconds(150)) delay = TimeSpan.FromMilliseconds(150);
            if (delay > TimeSpan.FromSeconds(60)) delay = TimeSpan.FromSeconds(60);
            await Task.Delay(delay);
            await RefreshAfterRemoteChangeAsync();
        }

        private async Task<(List<PendingRealtimeChange> Applied,
            Dictionary<PendingRealtimeChange, Exception> Failures)> ApplyIncrementalBatchAsync(
                List<PendingRealtimeChange> changes, bool replayCurrent = false)
        {
            var applied = new List<PendingRealtimeChange>();
            var failures = new Dictionary<PendingRealtimeChange, Exception>();
            var buffers = CardSetStorage.LoadAllSetsSafe()
                .Where(course => !string.IsNullOrWhiteSpace(course.ServerId))
                .ToDictionary(
                    course => course.ServerId!,
                    course => new RealtimeCourseBuffer
                    {
                        Course = course,
                        Cards = CardSetStorage.LoadVocabularyItems(course)
                    },
                    StringComparer.OrdinalIgnoreCase);

            foreach (var change in changes)
            {
                try
                {
                    ApplyIncrementalChangeAsync(change, buffers, replayCurrent);
                    applied.Add(change);
                }
                catch (Exception ex)
                {
                    failures[change] = ex;
                }
            }

            foreach (var buffer in buffers.Values.Where(item => item.Dirty))
            {
                for (var index = 0; index < buffer.Cards.Count; index++)
                    if (buffer.Cards[index].Position < 0) buffer.Cards[index].Position = index;
                buffer.Cards = buffer.Cards.OrderBy(card => card.Position)
                    .ThenBy(card => card.Id, StringComparer.Ordinal).ToList();
                buffer.Course.Items = buffer.Cards;
                buffer.Course.VocabCount = buffer.Cards.Count;
                CardSetStorage.SaveSetJson(buffer.Course);
            }
            await Task.CompletedTask;
            return (applied, failures);
        }

        private void ApplyIncrementalChangeAsync(
            PendingRealtimeChange change,
            Dictionary<string, RealtimeCourseBuffer> buffers, bool replayCurrent)
        {
            var row = change.Source;
            if (row.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"Payload {change.Key} không có record/old_record.");
            var auth = SettingsService.Load().Auth;
            var ownerId = ReadRealtimeString(row, "owner_id");
            if (auth == null || string.IsNullOrWhiteSpace(auth.UserId) ||
                (!string.IsNullOrWhiteSpace(ownerId) &&
                 !string.Equals(ownerId, auth.UserId, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException($"Payload {change.Key} sai owner_id.");

            var deleted = change.Type == "DELETE" ||
                          !string.IsNullOrWhiteSpace(ReadRealtimeString(row, "deleted_at"));
            var revision = ReadRealtimeInt64(row, "revision");
            var lastDeviceId = ReadRealtimeString(row, "last_device_id");
            var lastMutationId = ReadRealtimeString(row, "last_mutation_id");
            var localDeviceId = EnsureSyncV2DeviceId();

            if (change.Table == "topics")
            {
                var topics = TopicStorage.LoadAllTopics(includeDeleted: true);
                var topic = topics.FirstOrDefault(item =>
                    string.Equals(item.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                ThrowIfRealtimeCompetesWithPendingMutation(
                    change.Table, topic?.Id, change.Id, lastMutationId);
                if (IsRealtimeEchoOrOld(topic?.Revision ?? 0, topic?.LastDeviceId,
                    topic?.LastMutationId, revision, lastDeviceId, lastMutationId, localDeviceId, replayCurrent)) return;
                if (deleted)
                {
                    topic ??= new Topic { Id = BuildSyncedLocalId("topic", change.Id ?? Guid.NewGuid().ToString()), ServerId = change.Id };
                    topic.DeletedAt = ReadRealtimeString(row, "deleted_at");
                    if (string.IsNullOrWhiteSpace(topic.DeletedAt)) topic.DeletedAt = DateTime.UtcNow.ToString("O");
                    topic.Revision = revision;
                    topic.LastDeviceId = lastDeviceId;
                    topic.LastMutationId = lastMutationId;
                    foreach (var child in buffers.Where(item => item.Value.Course.TopicId == topic.Id).ToList())
                    {
                        if (!CardSetStorage.DeleteSetById(child.Value.Course.Id)) throw new IOException("Không lưu được thay đổi xóa học phần từ server.");
                        buffers.Remove(child.Key);
                    }
                    TopicStorage.SaveTopic(topic);
                    return;
                }
                var name = ReadRequiredRealtimeString(row, "name", change.Key);
                topic ??= new Topic
                {
                    Id = BuildSyncedLocalId("topic", change.Id ?? Guid.NewGuid().ToString()),
                    ServerId = change.Id
                };
                topic.Title = name;
                topic.DeletedAt = null;
                topic.Revision = revision;
                topic.LastDeviceId = lastDeviceId;
                topic.LastMutationId = lastMutationId;
                topic.LastSyncedHash = ComputeHash(topic.Title);
                topic.CreatedAt = ReadRealtimeDate(row, "created_at") ?? topic.CreatedAt;
                TopicStorage.SaveTopic(topic);
                return;
            }

            if (change.Table == "courses")
            {
                var local = buffers.Values.FirstOrDefault(item =>
                    string.Equals(item.Course.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                ThrowIfRealtimeCompetesWithPendingMutation(
                    change.Table, local?.Course.Id, change.Id, lastMutationId);
                if (IsRealtimeEchoOrOld(local?.Course.Revision ?? 0, local?.Course.LastDeviceId,
                    local?.Course.LastMutationId, revision, lastDeviceId, lastMutationId, localDeviceId, replayCurrent)) return;
                if (deleted)
                {
                    if (local != null)
                    {
                        if (!CardSetStorage.DeleteSetById(local.Course.Id ?? local.Course.FolderName)) throw new IOException("Không lưu được thay đổi xóa học phần từ server.");
                        if (!string.IsNullOrWhiteSpace(change.Id)) buffers.Remove(change.Id);
                    }
                    return;
                }
                var title = ReadRequiredRealtimeString(row, "title", change.Key);
                var topicServerId = ReadRealtimeString(row, "topic_id");
                var parent = string.IsNullOrWhiteSpace(topicServerId) ? null : TopicStorage.LoadAllTopics(includeDeleted: true).FirstOrDefault(topic =>
                    string.Equals(topic.ServerId, topicServerId, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrWhiteSpace(topicServerId) && parent == null)
                    throw new InvalidDataException($"Course {change.Id} references a topic not downloaded yet.");
                if (!string.IsNullOrWhiteSpace(parent?.DeletedAt))
                {
                    if (local != null)
                    {
                        if (!CardSetStorage.DeleteSetById(local.Course.Id)) throw new IOException("Không lưu được thay đổi xóa học phần từ server.");
                        buffers.Remove(change.Id!);
                    }
                    return;
                }
                if (local == null)
                {
                    var course = new CardSet
                    {
                        Id = BuildSyncedLocalId("set", change.Id ?? Guid.NewGuid().ToString()),
                        ServerId = change.Id,
                        Items = new List<CardItem>()
                    };
                    local = new RealtimeCourseBuffer { Course = course, Cards = course.Items };
                    if (!string.IsNullOrWhiteSpace(change.Id)) buffers[change.Id] = local;
                }
                local.Course.Title = title;
                local.Course.Description = ReadRealtimeString(row, "description");
                local.Course.Language = ReadRealtimeString(row, "language_name");
                local.Course.LanguageCode = ReadRealtimeString(row, "language_code");
                local.Course.IsFavorite = ReadRealtimeBool(row, "is_favorite");
                local.Course.IsArchived = ReadRealtimeBool(row, "is_archived");
                local.Course.TopicId = parent?.Id;
                local.Course.Revision = revision;
                local.Course.LastDeviceId = lastDeviceId;
                local.Course.LastMutationId = lastMutationId;
                local.Course.LastSyncedHash = CourseHash(local.Course);
                local.Course.SyncOrigin = "remote";
                local.Course.HasLocalNameConflict = false;
                local.Course.CreatedAt = ReadRealtimeDate(row, "created_at") ?? local.Course.CreatedAt;
                local.Dirty = true;
                return;
            }

            if (change.Table == "cards")
            {
                var courseServerId = ReadRealtimeString(row, "course_id");
                if (string.IsNullOrWhiteSpace(courseServerId) && deleted)
                    courseServerId = buffers.FirstOrDefault(pair => pair.Value.Cards.Any(card => card.Id == change.Id)).Key ?? "";
                if (!buffers.TryGetValue(courseServerId, out var buffer))
                {
                    // A course tombstone is ordered before its descendant
                    // tombstones in the same batch. Once the parent folder is
                    // gone, a deleted child is already reflected locally.
                    if (deleted) return;
                    throw new InvalidDataException($"Payload {change.Key} tham chiếu course chưa có local.");
                }
                var card = buffer.Cards.FirstOrDefault(item =>
                    string.Equals(item.Id, change.Id, StringComparison.OrdinalIgnoreCase));
                ThrowIfRealtimeCompetesWithPendingMutation(
                    change.Table, card?.Id, change.Id, lastMutationId);
                if (IsRealtimeEchoOrOld(card?.Revision ?? 0, card?.LastDeviceId,
                    card?.LastMutationId, revision, lastDeviceId, lastMutationId, localDeviceId, replayCurrent)) return;
                if (deleted)
                {
                    if (card != null)
                    {
                        buffer.Cards.Remove(card);
                        buffer.Dirty = true;
                    }
                    return;
                }
                card ??= new CardItem { Id = change.Id ?? Guid.NewGuid().ToString() };
                if (!buffer.Cards.Contains(card)) buffer.Cards.Add(card);
                card.Term = ReadRequiredRealtimeString(row, "term", change.Key);
                card.Definition = ReadRequiredRealtimeString(row, "definition", change.Key);
                card.Pinyin = NullIfEmpty(ReadRealtimeString(row, "pronunciation"));
                card.IsStarred = ReadRealtimeBool(row, "is_favorite");
                card.IsHidden = ReadRealtimeBool(row, "is_hidden");
                card.RawText = NullIfEmpty(ReadRealtimeString(row, "raw_text"));
                card.InputFormat = NullIfEmpty(ReadRealtimeString(row, "input_format"));
                card.ExtraMeaning = NullIfEmpty(ReadRealtimeString(row, "extra_meaning"));
                card.Note = NullIfEmpty(ReadRealtimeString(row, "note"));
                card.ImagePath = NullIfEmpty(ReadRealtimeString(row, "image_path"));
                card.AudioPath = NullIfEmpty(ReadRealtimeString(row, "audio_path"));
                card.Position = ReadRealtimeInt(row, "position");
                card.Revision = revision;
                card.LastDeviceId = lastDeviceId;
                card.LastMutationId = lastMutationId;
                card.LastSyncedHash = CardHash(card);
                buffer.Dirty = true;
                return;
            }

            if (change.Table == "review_states")
            {
                var cardId = ReadRequiredRealtimeString(row, "card_id", change.Key);
                var pair = buffers.Values
                    .Select(buffer => (Buffer: buffer, Card: buffer.Cards.FirstOrDefault(card =>
                        string.Equals(card.Id, cardId, StringComparison.OrdinalIgnoreCase))))
                    .FirstOrDefault(item => item.Card != null);
                if (pair.Card == null || pair.Buffer == null)
                {
                    if (deleted) return;
                    throw new InvalidDataException($"Payload {change.Key} tham chiếu card chưa có local.");
                }
                var card = pair.Card;
                ThrowIfRealtimeCompetesWithPendingMutation(
                    change.Table, card.Id, change.Id, lastMutationId);
                if (IsRealtimeEchoOrOld(card.SrsRevision, card.SrsLastDeviceId,
                    card.SrsLastMutationId, revision, lastDeviceId, lastMutationId, localDeviceId, replayCurrent)) return;
                if (deleted)
                {
                    SpacedRepetitionService.ClearSrs(card);
                }
                else
                {
                    card.SrsLevel = ReadRealtimeInt(row, "level");
                    card.SrsEaseFactor = ReadRealtimeDouble(row, "ease_factor", 2.5);
                    card.SrsIntervalDays = ReadRealtimeInt(row, "interval_days");
                    card.SrsReviewCount = ReadRealtimeInt(row, "repetition_count");
                    card.SrsCorrectCount = ReadRealtimeInt(row, "correct_count");
                    card.SrsLapseCount = ReadRealtimeInt(row, "wrong_count");
                    card.SrsLastReviewedAt = NullIfEmpty(ReadRealtimeString(row, "last_reviewed_at"));
                    card.SrsDueDate = NullIfEmpty(ReadRealtimeString(row, "next_review_at"));
                }
                card.SrsRevision = revision;
                card.SrsLastDeviceId = lastDeviceId;
                card.SrsLastMutationId = lastMutationId;
                pair.Buffer.Dirty = true;
                return;
            }

            if (change.Table == "card_examples")
            {
                var cardId = ReadRequiredRealtimeString(row, "card_id", change.Key);
                var buffer = buffers.Values.FirstOrDefault(item => item.Cards.Any(card => card.Id == cardId));
                if (buffer == null)
                {
                    if (deleted) return;
                    throw new InvalidDataException($"Example {change.Id} references a card not downloaded yet.");
                }
                RemoteCardExampleStore.Apply(buffer.Course, row, deleted);
                return;
            }

            throw new InvalidDataException($"Bảng Realtime không hỗ trợ: {change.Table}");
        }

        private void ThrowIfRealtimeCompetesWithPendingMutation(
            string table,
            string? localEntityId,
            string? remoteId,
            string? remoteMutationId)
        {
            List<SyncMutation> pending;
            lock (_syncV2QueueLock)
            {
                var auth = SettingsService.Load().Auth;
                pending = auth?.PendingMutations?.ToList()
                          ?? new List<SyncMutation>();
                if (auth?.DeadLetterMutations != null)
                {
                    pending.AddRange(auth.DeadLetterMutations.Where(mutation =>
                        !mutation.LastError.StartsWith("resolved-remote-wins:", StringComparison.OrdinalIgnoreCase) &&
                        mutation.LastError.Contains("sync conflict", StringComparison.OrdinalIgnoreCase)));
                }
            }
            var matches = pending.Any(mutation =>
                string.Equals(mutation.Table, table, StringComparison.OrdinalIgnoreCase) &&
                ((!string.IsNullOrWhiteSpace(remoteMutationId) &&
                  string.Equals(mutation.MutationId, remoteMutationId, StringComparison.OrdinalIgnoreCase)) ||
                 (!string.IsNullOrWhiteSpace(localEntityId) &&
                  (string.Equals(mutation.EntityId, localEntityId, StringComparison.OrdinalIgnoreCase) ||
                   mutation.EntityId.StartsWith(localEntityId + ":", StringComparison.OrdinalIgnoreCase))) ||
                 (!string.IsNullOrWhiteSpace(remoteId) &&
                  string.Equals(mutation.RemoteId, remoteId, StringComparison.OrdinalIgnoreCase))));
            if (matches)
                throw new IOException($"Payload {table}/{remoteId} đang cạnh tranh với mutation local chưa ACK.");
        }

        private static bool IsRealtimeEchoOrOld(
            long localRevision,
            string? localDeviceId,
            string? localMutationId,
            long remoteRevision,
            string? remoteDeviceId,
            string? remoteMutationId,
            string thisDeviceId, bool replayCurrent = false)
        {
            if (replayCurrent && remoteRevision > 0 && remoteRevision == localRevision) return false;
            if (remoteRevision > 0 && remoteRevision <= localRevision) return true;
            return !string.IsNullOrWhiteSpace(remoteMutationId) &&
                   string.Equals(remoteDeviceId, thisDeviceId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(localDeviceId, remoteDeviceId, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(localMutationId, remoteMutationId, StringComparison.OrdinalIgnoreCase);
        }

        private static string ReadRequiredRealtimeString(JsonElement row, string name, string key)
        {
            var value = ReadRealtimeString(row, name);
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidDataException($"Payload {key} thiếu trường bắt buộc {name}.");
            return value;
        }

        private static string ReadRealtimeString(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null
                ? value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.ToString()
                : "";

        private static int ReadRealtimeInt(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.TryGetInt32(out var result) ? result : 0;

        private static long ReadRealtimeInt64(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.TryGetInt64(out var result) ? result : 0;

        private static double ReadRealtimeDouble(JsonElement row, string name, double fallback) =>
            row.TryGetProperty(name, out var value) && value.TryGetDouble(out var result) ? result : fallback;

        private static bool ReadRealtimeBool(JsonElement row, string name) =>
            row.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        private static DateTime? ReadRealtimeDate(JsonElement row, string name) =>
            DateTime.TryParse(ReadRealtimeString(row, name), CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind, out var value) ? value.ToLocalTime() : null;

        private static string? NullIfEmpty(string? value) =>
            string.IsNullOrWhiteSpace(value) ? null : value;

        private Task RunRealtimeDeltaCatchUpAsync(CancellationToken cancellationToken) =>
            PullAccountChangesAsync(cancellationToken);

        /* Legacy REST-after-WebSocket implementation retained below for
           comparison only. Sync v2 applies record/old_record directly.
        private async Task RefreshAfterRemoteChangeLegacyAsync()
        {
            if (Interlocked.Exchange(ref _remoteRefreshScheduled, 1) != 0) return;
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1200));
                
                List<PendingRealtimeChange> changesToProcess;
                lock (_realtimeLock)
                {
                    changesToProcess = new List<PendingRealtimeChange>(_pendingChanges);
                    _pendingChanges.Clear();
                }

                if (changesToProcess.Count == 0) return;

                if (!IsLoggedIn || IsSyncing || Volatile.Read(ref _liveMutationDepth) > 0 ||
                    DateTime.UtcNow - _lastLiveMutationFinishedUtc < TimeSpan.FromSeconds(3))
                {
                    ServerLogService.Log("Realtime: Bỏ qua đợt đồng bộ tự động do trạng thái không phù hợp (đang sync, đang đột biến hoặc chưa đăng nhập).");
                    return;
                }

                IsApplyingRemoteChanges = true;
                await _mutationGate.WaitAsync();
                try
                {
                    ServerLogService.Log($"Realtime: Bắt đầu áp dụng tăng cường {changesToProcess.Count} thay đổi...");
                    var mustReconcileDeletedReviewStates = false;
                    foreach (var change in changesToProcess)
                    {
                        // With PostgreSQL's default replica identity a DELETE payload only
                        // contains the primary key in old_record.  review_states.id is not
                        // the card id, so reconcile once after the batch when card_id is
                        // unavailable instead of silently ignoring the deletion.
                        if (change.Table == "review_states" &&
                            change.Type == "DELETE" &&
                            string.IsNullOrWhiteSpace(change.CardId))
                        {
                            mustReconcileDeletedReviewStates = true;
                            continue;
                        }

                        await ApplyIncrementalChangeAsync(change);
                    }

                    if (mustReconcileDeletedReviewStates)
                        await ReconcileDeletedReviewStatesAsync();

                    ServerLogService.Log("Realtime: Tăng cường đồng bộ hoàn tất.");
                    RemoteDataChanged?.Invoke();
                }
                finally
                {
                    _mutationGate.Release();
                    IsApplyingRemoteChanges = false;
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Realtime LỖI: Lỗi đồng bộ tự động => {ex.Message}");
                Debug.WriteLine($"Supabase Realtime refresh failed: {ex.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref _remoteRefreshScheduled, 0);

                // Changes can arrive while this worker is applying the previous
                // batch. Their scheduling attempt sees the flag above and returns,
                // so explicitly start another pass if anything is still queued.
                lock (_realtimeLock)
                {
                    if (_pendingChanges.Count > 0)
                        _ = RefreshAfterRemoteChangeAsync();
                }
            }
        }

        private async Task ReconcileDeletedReviewStatesAsync()
        {
            var auth = SettingsService.Load().Auth;
            if (auth == null || string.IsNullOrWhiteSpace(auth.UserId))
                return;

            var fetchResult = new SyncResult();
            var remoteReviews = await FetchAllRowsAsync(
                $"/rest/v1/review_states?owner_id=eq.{Uri.EscapeDataString(auth.UserId)}&select=card_id",
                "SRS Realtime",
                fetchResult);
            var remoteCardIds = new HashSet<string>(
                remoteReviews
                    .Select(row => GetStringValue(row.TryGetValue("card_id", out var cardId) ? cardId : null))
                    .Where(cardId => !string.IsNullOrWhiteSpace(cardId))!,
                StringComparer.OrdinalIgnoreCase);

            var resetCount = 0;
            foreach (var course in CardSetStorage.LoadAllSetsSafe()
                         .Where(item => !string.IsNullOrWhiteSpace(item.ServerId)))
            {
                var cards = CardSetStorage.LoadVocabularyItems(course);
                var changed = false;
                foreach (var card in cards)
                {
                    if (string.IsNullOrWhiteSpace(card.Id) ||
                        !SpacedRepetitionService.IsReviewed(card) ||
                        remoteCardIds.Contains(card.Id))
                    {
                        continue;
                    }

                    SpacedRepetitionService.ClearSrs(card);
                    changed = true;
                    resetCount++;
                }

                if (!changed) continue;

                CardSetStorage.WriteCardsToFile(course.VocabsFilePath, cards);
                course.Items = cards;
                CardSetStorage.SaveSetJson(course);
            }

            ServerLogService.Log($"Realtime Sync: Đã đối chiếu DELETE SRS và reset {resetCount} thẻ local không còn trạng thái trên server.");
        }

        private async Task ApplyIncrementalChangeAsync(PendingRealtimeChange change)
        {
            try
            {
                if (change.Table == "topics")
                {
                    if (change.Type == "DELETE")
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            var localTopic = TopicStorage.LoadAllTopics().FirstOrDefault(t => string.Equals(t.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                            if (localTopic != null)
                            {
                                ServerLogService.Log($"Realtime Sync: Xóa chủ đề local '{localTopic.Title}' do bị xóa trên server.");
                                TopicStorage.DeleteTopic(localTopic.Id);
                            }
                        }
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            ServerLogService.Log($"Realtime Sync: Đang tải thông tin chi tiết chủ đề id={change.Id} từ server...");
                            using var response = await SendRequestAsync(HttpMethod.Get, $"/rest/v1/topics?id=eq.{Uri.EscapeDataString(change.Id)}");
                            if (response.IsSuccessStatusCode)
                            {
                                var content = await response.Content.ReadAsStringAsync();
                                var rows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
                                if (rows.Count > 0)
                                {
                                    var row = rows[0];
                                    var deletedAt = GetStringValue(row.TryGetValue("deleted_at", out var delObj) ? delObj : null);
                                    if (!string.IsNullOrEmpty(deletedAt))
                                    {
                                        var localTopic = TopicStorage.LoadAllTopics().FirstOrDefault(t => string.Equals(t.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                                        if (localTopic != null)
                                        {
                                            ServerLogService.Log($"Realtime Sync: Xóa chủ đề local '{localTopic.Title}' do bị soft-delete trên server.");
                                            TopicStorage.DeleteTopic(localTopic.Id);
                                        }
                                    }
                                    else
                                    {
                                        var title = GetStringValue(row.TryGetValue("name", out var nameObj) ? nameObj : null) ?? "Untitled";
                                        var localTopics = TopicStorage.LoadAllTopics();
                                        var localTopic = localTopics.FirstOrDefault(t => string.Equals(t.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                                        if (localTopic == null)
                                        {
                                            localTopic = new Topic { Id = BuildSyncedLocalId("topic", change.Id), ServerId = change.Id };
                                            localTopics.Add(localTopic);
                                        }
                                        localTopic.Title = title;
                                        localTopic.CreatedAt = ParseRemoteDate(row, "updated_at");
                                        TopicStorage.SaveAllTopics(localTopics);
                                        ServerLogService.Log($"Realtime Sync: Cập nhật thành công chủ đề local '{title}'.");
                                    }
                                }
                            }
                        }
                    }
                }
                else if (change.Table == "courses")
                {
                    if (change.Type == "DELETE")
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            var localCourse = CardSetStorage.LoadAllSetsSafe().FirstOrDefault(c => string.Equals(c.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                            if (localCourse != null)
                            {
                                ServerLogService.Log($"Realtime Sync: Xóa học phần local '{localCourse.Title}' do bị xóa trên server.");
                                CardSetStorage.DeleteSetById(localCourse.Id ?? localCourse.FolderName);
                            }
                        }
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            ServerLogService.Log($"Realtime Sync: Đang tải thông tin chi tiết học phần id={change.Id} từ server...");
                            using var response = await SendRequestAsync(HttpMethod.Get, $"/rest/v1/courses?id=eq.{Uri.EscapeDataString(change.Id)}");
                            if (response.IsSuccessStatusCode)
                            {
                                var content = await response.Content.ReadAsStringAsync();
                                var rows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
                                if (rows.Count > 0)
                                {
                                    var row = rows[0];
                                    var deletedAt = GetStringValue(row.TryGetValue("deleted_at", out var delObj) ? delObj : null);
                                    if (!string.IsNullOrEmpty(deletedAt))
                                    {
                                        var localCourse = CardSetStorage.LoadAllSetsSafe().FirstOrDefault(c => string.Equals(c.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                                        if (localCourse != null)
                                        {
                                            ServerLogService.Log($"Realtime Sync: Xóa học phần local '{localCourse.Title}' do bị soft-delete trên server.");
                                            CardSetStorage.DeleteSetById(localCourse.Id ?? localCourse.FolderName);
                                        }
                                    }
                                    else
                                    {
                                        var title = GetStringValue(row.TryGetValue("title", out var titleObj) ? titleObj : null) ?? "Untitled";
                                        var desc = GetStringValue(row.TryGetValue("description", out var descObj) ? descObj : null);
                                        var langName = GetStringValue(row.TryGetValue("language_name", out var lnObj) ? lnObj : null);
                                        var langCode = GetStringValue(row.TryGetValue("language_code", out var lcObj) ? lcObj : null);
                                        var topicServerId = GetStringValue(row.TryGetValue("topic_id", out var tObj) ? tObj : null);

                                        string? localTopicId = null;
                                        if (!string.IsNullOrEmpty(topicServerId))
                                        {
                                            var localTopic = TopicStorage.LoadAllTopics().FirstOrDefault(t => string.Equals(t.ServerId, topicServerId, StringComparison.OrdinalIgnoreCase));
                                            if (localTopic != null) localTopicId = localTopic.Id;
                                        }

                                        var localCourses = CardSetStorage.LoadAllSetsSafe().ToList();
                                        var localCourse = localCourses.FirstOrDefault(c => string.Equals(c.ServerId, change.Id, StringComparison.OrdinalIgnoreCase));
                                        bool isNew = localCourse == null;
                                        localCourse ??= new CardSet { Id = BuildSyncedLocalId("set", change.Id), ServerId = change.Id };

                                        localCourse.Title = title;
                                        localCourse.Description = desc;
                                        localCourse.Language = langName;
                                        localCourse.LanguageCode = langCode;
                                        localCourse.TopicId = localTopicId;
                                        localCourse.CreatedAt = ParseRemoteDate(row, "updated_at");
                                        localCourse.SyncOrigin = "remote";
                                        localCourse.HasLocalNameConflict = false;

                                        if (isNew)
                                        {
                                            localCourse.Items = new List<CardItem>();
                                        }
                                        CardSetStorage.SaveSetJson(localCourse);
                                        ServerLogService.Log($"Realtime Sync: Cập nhật thành công học phần local '{title}'.");
                                    }
                                }
                            }
                        }
                    }
                }
                else if (change.Table == "cards")
                {
                    if (change.Type == "DELETE")
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            var (course, localCards, card) = FindLocalCardById(change.Id);
                            if (course != null && card != null)
                            {
                                ServerLogService.Log($"Realtime Sync: Xóa thẻ '{card.Term}' trong học phần '{course.Title}' do bị xóa trên server.");
                                localCards.Remove(card);
                                CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards);
                                course.Items = localCards;
                                course.VocabCount = localCards.Count;
                                CardSetStorage.SaveSetJson(course);
                            }
                        }
                    }
                    else
                    {
                        if (!string.IsNullOrEmpty(change.Id))
                        {
                            ServerLogService.Log($"Realtime Sync: Đang tải thông tin chi tiết thẻ id={change.Id} từ server...");
                            using var response = await SendRequestAsync(HttpMethod.Get, $"/rest/v1/cards?id=eq.{Uri.EscapeDataString(change.Id)}");
                            if (response.IsSuccessStatusCode)
                            {
                                var content = await response.Content.ReadAsStringAsync();
                                var rows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
                                if (rows.Count > 0)
                                {
                                    var row = rows[0];
                                    var deletedAt = GetStringValue(row.TryGetValue("deleted_at", out var delObj) ? delObj : null);
                                    if (!string.IsNullOrEmpty(deletedAt))
                                    {
                                        var (course, localCards, card) = FindLocalCardById(change.Id);
                                        if (course != null && card != null)
                                        {
                                            ServerLogService.Log($"Realtime Sync: Xóa thẻ '{card.Term}' trong học phần '{course.Title}' do bị soft-delete trên server.");
                                            localCards.Remove(card);
                                            CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards);
                                            course.Items = localCards;
                                            course.VocabCount = localCards.Count;
                                            CardSetStorage.SaveSetJson(course);
                                        }
                                    }
                                    else
                                    {
                                        var term = GetStringValue(row.TryGetValue("term", out var termObj) ? termObj : null) ?? "";
                                        var definition = GetStringValue(row.TryGetValue("definition", out var defObj) ? defObj : null) ?? "";
                                        var pronunciation = GetStringValue(row.TryGetValue("pronunciation", out var pronObj) ? pronObj : null);
                                        var courseServerId = GetStringValue(row.TryGetValue("course_id", out var courseIdObj) ? courseIdObj : null);

                                        if (!string.IsNullOrEmpty(courseServerId))
                                        {
                                            var localCourse = CardSetStorage.LoadAllSetsSafe().FirstOrDefault(c => string.Equals(c.ServerId, courseServerId, StringComparison.OrdinalIgnoreCase));
                                            if (localCourse != null)
                                            {
                                                var localCards = CardSetStorage.LoadVocabularyItems(localCourse);
                                                var card = localCards.FirstOrDefault(x => string.Equals(x.Id, change.Id, StringComparison.OrdinalIgnoreCase));
                                                
                                                var reviewsByCardId = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
                                                using var revResponse = await SendRequestAsync(HttpMethod.Get, $"/rest/v1/review_states?card_id=eq.{Uri.EscapeDataString(change.Id)}");
                                                if (revResponse.IsSuccessStatusCode)
                                                {
                                                    var revContent = await revResponse.Content.ReadAsStringAsync();
                                                    var revRows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(revContent) ?? new();
                                                    if (revRows.Count > 0)
                                                    {
                                                        reviewsByCardId[change.Id] = revRows[0];
                                                    }
                                                }

                                                var updatedCard = BuildLocalCard(row, reviewsByCardId);
                                                if (card != null)
                                                {
                                                    card.Term = updatedCard.Term;
                                                    card.Definition = updatedCard.Definition;
                                                    card.Pinyin = updatedCard.Pinyin;
                                                    card.SrsLevel = updatedCard.SrsLevel;
                                                    card.SrsReviewCount = updatedCard.SrsReviewCount;
                                                    card.SrsLapseCount = updatedCard.SrsLapseCount;
                                                    card.SrsDueDate = updatedCard.SrsDueDate;
                                                    card.SrsLastReviewedAt = updatedCard.SrsLastReviewedAt;
                                                    ServerLogService.Log($"Realtime Sync: Cập nhật thành công thẻ '{term}' trong học phần '{localCourse.Title}'.");
                                                }
                                                else
                                                {
                                                    localCards.Add(updatedCard);
                                                    ServerLogService.Log($"Realtime Sync: Thêm mới thành công thẻ '{term}' vào học phần '{localCourse.Title}'.");
                                                }

                                                CardSetStorage.WriteCardsToFile(localCourse.VocabsFilePath, localCards);
                                                localCourse.Items = localCards;
                                                localCourse.VocabCount = localCards.Count;
                                                CardSetStorage.SaveSetJson(localCourse);
                                            }
                                            else
                                            {
                                                ServerLogService.Log($"Realtime Sync: Không tìm thấy học phần local có ServerId={courseServerId} để thêm/sửa thẻ '{term}'.");
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }
                else if (change.Table == "review_states")
                {
                    if (!string.IsNullOrEmpty(change.CardId))
                    {
                        var (course, localCards, card) = FindLocalCardById(change.CardId);
                        if (course != null && card != null)
                        {
                            if (change.Type == "DELETE")
                            {
                                ServerLogService.Log($"Realtime Sync: Xóa SRS của thẻ '{card.Term}' do bị xóa trên server.");
                                card.SrsLevel = 0;
                                card.SrsReviewCount = 0;
                                card.SrsLapseCount = 0;
                                card.SrsDueDate = null;
                                card.SrsLastReviewedAt = null;

                                CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards);
                                course.Items = localCards;
                                CardSetStorage.SaveSetJson(course);
                            }
                            else
                            {
                                ServerLogService.Log($"Realtime Sync: Đang tải thông tin chi tiết SRS cho thẻ '{card.Term}'...");
                                using var response = await SendRequestAsync(HttpMethod.Get, $"/rest/v1/review_states?card_id=eq.{Uri.EscapeDataString(change.CardId)}");
                                if (response.IsSuccessStatusCode)
                                {
                                    var content = await response.Content.ReadAsStringAsync();
                                    var rows = JsonSerializer.Deserialize<List<Dictionary<string, object>>>(content) ?? new();
                                    if (rows.Count > 0)
                                    {
                                        var row = rows[0];
                                        card.SrsLevel = GetIntValue(row.TryGetValue("level", out var l) ? l : null) ?? 0;
                                        card.SrsReviewCount = GetIntValue(row.TryGetValue("repetition_count", out var rc) ? rc : null) ?? 0;
                                        card.SrsLapseCount = GetIntValue(row.TryGetValue("wrong_count", out var wc) ? wc : null) ?? 0;
                                        var due = GetStringValue(row.TryGetValue("next_review_at", out var d) ? d : null);
                                        var reviewed = GetStringValue(row.TryGetValue("last_reviewed_at", out var rv) ? rv : null);
                                        card.SrsDueDate = DateTime.TryParse(due, out var dueDate) ? dueDate.ToString("O") : null;
                                        card.SrsLastReviewedAt = DateTime.TryParse(reviewed, out var reviewedDate) ? reviewedDate.ToString("O") : null;

                                        CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards);
                                        course.Items = localCards;
                                        CardSetStorage.SaveSetJson(course);
                                        ServerLogService.Log($"Realtime Sync: Cập nhật thành công SRS của thẻ '{card.Term}' (Level={card.SrsLevel}, Reps={card.SrsReviewCount}).");
                                    }
                                    else
                                    {
                                        ServerLogService.Log($"Realtime Sync: Reset SRS của thẻ '{card.Term}' do không tìm thấy trên server.");
                                        card.SrsLevel = 0;
                                        card.SrsReviewCount = 0;
                                        card.SrsLapseCount = 0;
                                        card.SrsDueDate = null;
                                        card.SrsLastReviewedAt = null;

                                        CardSetStorage.WriteCardsToFile(course.VocabsFilePath, localCards);
                                        course.Items = localCards;
                                        CardSetStorage.SaveSetJson(course);
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Realtime Sync LỖI áp dụng thay đổi trên bảng '{change.Table}': {ex.Message}");
            }
        }

        */
        private (CardSet? course, List<CardItem> localCards, CardItem? card) FindLocalCardById(string cardId)
        {
            var courses = CardSetStorage.LoadAllSetsSafe();
            foreach (var c in courses)
            {
                var cards = CardSetStorage.LoadVocabularyItems(c);
                var match = cards.FirstOrDefault(x => string.Equals(x.Id, cardId, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                {
                    return (c, cards, match);
                }
            }
            return (null, new List<CardItem>(), null);
        }
    }
}
