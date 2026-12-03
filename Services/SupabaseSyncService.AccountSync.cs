#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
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
        private readonly SemaphoreSlim _accountPullGate = new(1, 1);

        // The same (updated_at, id), owner-scoped page protocol as Flutter.
        // WebSocket delivery is an optimization, not a durable download cursor.
        public Task PullAccountChangesAsync(CancellationToken ct = default) =>
            PullAccountChangesCoreAsync(ct, false, null);

        private async Task PullAccountChangesCoreAsync(CancellationToken ct, bool manual, SyncResult? summary)
        {
            if (!IsLoggedIn) { if (manual) throw new InvalidOperationException("Chưa đăng nhập để đồng bộ."); return; }
            if (!manual && IsSyncing) return;
            if (manual) await _accountPullGate.WaitAsync(ct);
            else if (!await _accountPullGate.WaitAsync(0, ct)) return;
            try
            {
                await EnsureValidTokenAsync();
                var ownerId = SettingsService.Load().Auth.UserId;
                var anyFailures = false;
                if (!Guid.TryParse(ownerId, out _)) return;
                foreach (var table in RealtimeTables)
                {
                    AccountSyncCursor? cursor;
                    lock (_syncV2QueueLock)
                    {
                        var settings = SettingsService.Load();
                        var state = settings.Auth;
                        if (state.UserId != ownerId) return;
                        state.AccountCursors ??= new();
                        state.AccountDirtyTables ??= new();
                        // Replay once after adding examples and preserving topic tombstones.
                        if (state.AccountPullVersion < 6)
                        {
                            state.AccountCursors.Clear();
                            state.AccountPullVersion = 6;
                            SettingsService.Save(settings);
                        }
                        if (state.AccountDirtyTables.Remove(table))
                        {
                            state.AccountCursors.Remove(table);
                            SettingsService.Save(settings);
                        }
                        state.AccountCursors.TryGetValue(table, out cursor);
                        if (manual) cursor = null;
                        if (cursor != null && (!DateTimeOffset.TryParse(cursor.UpdatedAt, out _) || !Guid.TryParse(cursor.Id, out _))) cursor = null;
                    }
                    var upperRows = await ReadAccountPageAsync(table, ownerId, null, null, true, ct);
                    if (upperRows.Count == 0) continue;
                    var upper = ReadAccountCursor(upperRows[0]);
                    var checkpointBlocked = false;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        if ((!manual && IsSyncing) || SettingsService.Load().Auth.UserId != ownerId) return;
                        var page = await ReadAccountPageAsync(table, ownerId, cursor, upper, false, ct);
                        if (page.Count == 0) break;
                        var changes = page.Select(row => new PendingRealtimeChange(
                            table, "UPDATE", ReadRealtimeString(row, "id"),
                            ReadRealtimeString(row, "card_id"), row, default)).ToList();
                        await _mutationGate.WaitAsync(ct);
                        var changed = false;
                        try
                        {
                            if ((!manual && IsSyncing) || SettingsService.Load().Auth.UserId != ownerId) return;
                            IsApplyingRemoteChanges = true;
                            var result = await ApplyIncrementalBatchAsync(changes, replayCurrent: true);
                            changed = result.Applied.Count > 0;
                            if (summary != null)
                            {
                                summary.Pulled += result.Applied.Count;
                                if (table == "topics") summary.RemoteTopics += page.Count;
                                if (table == "courses") { summary.RemoteCourses += page.Count; summary.PulledCourses += result.Applied.Count; }
                                if (table == "cards") { summary.RemoteCards += page.Count; summary.PulledCards += result.Applied.Count; }
                                if (table == "review_states") summary.RemoteReviewStates += page.Count;
                            }
                            // A conflicting row must not hide the rest of this page.
                            // Replay from the last safe checkpoint on the next pass.
                            if (result.Failures.Count > 0)
                            {
                                anyFailures = true;
                                checkpointBlocked = true;
                                ServerLogService.Log($"Account sync {table}: giữ {result.Failures.Count} dòng để thử lại.");
                                if (summary != null) summary.Error = "Một số dòng chưa áp dụng được; đã giữ checkpoint để tự thử lại.";
                            }
                            cursor = ReadAccountCursor(page[^1]);
                            if (!checkpointBlocked)
                            {
                                lock (_syncV2QueueLock)
                                {
                                    var latest = SettingsService.Load();
                                    if (latest.Auth.UserId != ownerId) return;
                                    latest.Auth.AccountCursors ??= new();
                                    if (latest.Auth.AccountDirtyTables.Contains(table))
                                        checkpointBlocked = true;
                                    else latest.Auth.AccountCursors[table] = cursor;
                                    SettingsService.Save(latest);
                                }
                            }
                        }
                        finally
                        {
                            IsApplyingRemoteChanges = false;
                            _mutationGate.Release();
                        }
                        if (changed) RemoteDataChanged?.Invoke();
                        if (page.Count < 500) break;
                    }
                }
                lock (_syncV2QueueLock)
                {
                    var settings = SettingsService.Load();
                    if (settings.Auth.UserId == ownerId && !anyFailures)
                    {
                        settings.Auth.LastSyncAt = DateTime.UtcNow.ToString("O");
                        SettingsService.Save(settings);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (Exception error)
            {
                ServerLogService.Log($"Account sync: giữ cache, sẽ tự thử lại. {error.Message}");
                if (manual) throw;
            }
            finally { _accountPullGate.Release(); }
        }

        private static AccountSyncCursor ReadAccountCursor(JsonElement row)
        {
            var timestamp = ReadRealtimeString(row, "updated_at");
            var id = ReadRealtimeString(row, "id");
            if (!DateTimeOffset.TryParse(timestamp, CultureInfo.InvariantCulture,
                    DateTimeStyles.RoundtripKind, out _) || !Guid.TryParse(id, out _))
                throw new System.IO.InvalidDataException("Invalid account sync checkpoint");
            return new AccountSyncCursor { UpdatedAt = timestamp, Id = id };
        }

        private async Task<List<JsonElement>> ReadAccountPageAsync(
            string table, string ownerId, AccountSyncCursor? after,
            AccountSyncCursor? through, bool newestOnly, CancellationToken ct)
        {
            if (!RealtimeTables.Contains(table)) throw new ArgumentException(nameof(table));
            static string Encode(string value) => Uri.EscapeDataString(value);
            var path = $"/rest/v1/{table}?owner_id=eq.{Encode(ownerId)}" +
                (newestOnly ? "&select=id,updated_at&order=updated_at.desc,id.desc&limit=1"
                            : "&select=*&order=updated_at.asc,id.asc&limit=500");
            if (through != null) path += "&updated_at=lte." + Encode(through.UpdatedAt);
            if (after != null)
            {
                var filter = $"(updated_at.gt.{after.UpdatedAt},and(updated_at.eq.{after.UpdatedAt},id.gt.{after.Id}))";
                path += "&or=" + Encode(filter);
            }
            ct.ThrowIfCancellationRequested();
            using var response = await SendRequestAsync(HttpMethod.Get, path);
            response.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return doc.RootElement.EnumerateArray().Select(row => row.Clone()).ToList();
        }
    }
}
