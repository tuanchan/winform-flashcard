#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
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

            public PendingRealtimeChange(string table, string type, string? id, string? cardId)
            {
                Table = table;
                Type = type;
                Id = id;
                CardId = cardId;
            }
        }

        private readonly List<PendingRealtimeChange> _pendingChanges = new();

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
                _realtimeTask = Task.Run(() => RunRealtimeLoopAsync(_realtimeCts.Token));
            }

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
                            ["table"] = table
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

                    using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    var heartbeat = SendRealtimeHeartbeatsAsync(socket, heartbeatCts.Token);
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

        private static async Task SendRealtimeHeartbeatsAsync(ClientWebSocket socket, CancellationToken cancellationToken)
        {
            var reference = 2;
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(25), cancellationToken);
                if (socket.State != WebSocketState.Open) return;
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
                if (!root.TryGetProperty("event", out var eventProperty) || eventProperty.GetString() != "postgres_changes")
                    return;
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
                            _pendingChanges.Add(new PendingRealtimeChange(table, type, id, cardId));
                        }
                        
                        _ = RefreshAfterRemoteChangeAsync();
                    }
                }
            }
            catch (Exception ex)
            {
                ServerLogService.Log($"Realtime LỖI xử lý message: {ex.Message}");
            }
        }

        private async Task RefreshAfterRemoteChangeAsync()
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
