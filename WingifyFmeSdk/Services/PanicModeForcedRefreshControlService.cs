#pragma warning disable 1587
/**
 * Copyright 2024-2026 Wingify Software Pvt. Ltd.
 *
 * Licensed under the Apache License, Version 2.0 (the "License");
 * you may not use this file except in compliance with the License.
 * You may obtain a copy of the License at
 *
 *    http://www.apache.org/licenses/LICENSE-2.0
 *
 * Unless required by applicable law or agreed to in writing, software
 * distributed under the License is distributed on an "AS IS" BASIS,
 * WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
 * See the License for the specific language governing permissions and
 * limitations under the License.
 */
#pragma warning restore 1587

using System;
using System.Collections.Generic;
using System.Globalization;
using WingifyFmeSdk.Constants;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Packages.Logger.Enums;

namespace WingifyFmeSdk.Services
{
    /// <summary>
    /// How a settings snapshot should apply panic / force-refresh control.
    /// </summary>
    public enum SettingsControlApplyMode
    {
        /// <summary>Init or explicit fetch: apply panic / refresh from this snapshot.</summary>
        APPLY = 0,

        /// <summary>Polling: confirm panic via collector ping; do not latch or extra-fetch yet.</summary>
        POLLING = 1,

        /// <summary>Post-ping / force-refresh pull: apply campaigns only; skip re-latching control.</summary>
        POST_PING_FETCH = 2
    }

    /// <summary>
    /// Outcome of one settings-control or collect-control application.
    /// </summary>
    public class SettingsControlResult
    {
        /// <summary>True when the incoming settings snapshot id is new.</summary>
        public bool IsNewSettingsSnapshot { get; set; }

        /// <summary>True when disable mode is latched on after this apply.</summary>
        public bool IsPanicModeActivated { get; set; }

        /// <summary>True when a forced settings refresh should run.</summary>
        public bool ShouldTriggerForceRefresh { get; set; }

        /// <summary>True when the refresh was caused by panic being cleared.</summary>
        public bool IsRefreshFromPanicClear { get; set; }

        /// <summary>True when a collector ping must confirm panic on/off before latching.</summary>
        public bool NeedsCollectPingConfirmation { get; set; }
    }

    /// <summary>
    /// Per-client kill-switch and forced settings refresh.
    /// Each <see cref="WingifyClient"/> owns its own instance (not process-wide).
    /// </summary>
    public class PanicModeForcedRefreshControlService
    {
        private bool _isPanicModeActive;
        private string _lastPanicTimestamp;
        private string _lastForceRefreshTimestamp;
        private string _lastSettingsTimestamp;
        private bool _isForcedSettingsRefreshInProgress;
        private bool _isPanicClearConfirmationInProgress;
        private Action _onPanicActivated;
        private Action<bool> _onPanicChanged;
        private readonly object _lock = new object();

        /// <summary>
        /// Registers the callback fired only on an off → on panic latch (e.g. discard queue).
        /// </summary>
        /// <param name="onPanicActivated">Discard-queue hook, or <c>null</c> to clear it.</param>
        /// <returns>void</returns>
        public void SetOnPanicActivated(Action onPanicActivated)
        {
            // Only the off→on edge should discard queued events (TTS-3132).
            _onPanicActivated = onPanicActivated;
        }

        /// <summary>
        /// Registers the callback fired when panic latch changes (on or off).
        /// </summary>
        /// <param name="onPanicChanged">Status notifier hook, or <c>null</c> to clear it.</param>
        public void SetOnPanicChanged(Action<bool> onPanicChanged)
        {
            lock (_lock)
            {
                _onPanicChanged = onPanicChanged;
            }
        }

        /// <summary>
        /// Returns whether disable mode is currently latched on.
        /// </summary>
        /// <returns><c>true</c> when client APIs must be blocked.</returns>
        public bool IsPanicModeActivated()
        {
            lock (_lock)
            {
                return _isPanicModeActive;
            }
        }

        /// <summary>
        /// Applies or defers panic / force-refresh from a settings snapshot.
        /// Behavior depends on <paramref name="mode"/> (APPLY, POLLING, or POST_PING_FETCH).
        /// </summary>
        /// <param name="rawSettings">Parsed settings JSON with snapshot id and optional <c>sdkMetaInfo</c>.</param>
        /// <param name="mode">How this snapshot was obtained. Defaults to <see cref="SettingsControlApplyMode.APPLY"/>.</param>
        /// <returns>Snapshot novelty, current panic latch, and whether ping or extra-fetch should run.</returns>
        public SettingsControlResult ApplySettingsControl(
            Dictionary<string, object> rawSettings,
            SettingsControlApplyMode mode = SettingsControlApplyMode.APPLY)
        {
            var result = new SettingsControlResult();
            if (rawSettings == null) return result;

            // Prefer lastUpdatedOn, then version, for snapshot identity (TTS-3135).
            string snapshotToken = ResolveSnapshotToken(rawSettings);
            if (snapshotToken == null)
            {
                // No usable snapshot id — leave control alone on this document.
                result.IsPanicModeActivated = IsPanicModeActivated();
                return result;
            }

            lock (_lock)
            {
                // Older or duplicate snapshot: log and skip control updates.
                if (IsStaleControlTimestamp(snapshotToken, _lastSettingsTimestamp))
                {
                    LogInfo("SETTINGS_SNAPSHOT_STALE", new Dictionary<string, string>
                    {
                        { "incoming", snapshotToken },
                        { "lastSeen", _lastSettingsTimestamp ?? string.Empty }
                    });
                    result.IsPanicModeActivated = _isPanicModeActive;
                    return result;
                }

                _lastSettingsTimestamp = snapshotToken;
                result.IsNewSettingsSnapshot = true;

                if (mode == SettingsControlApplyMode.POLLING)
                {
                    // Polling never latches or extra-fetches; it may only request a collector ping.
                    EvaluatePollingControlSignals(ResolveSettingsControlTimestamps(rawSettings), result);
                    result.IsPanicModeActivated = _isPanicModeActive;
                    return result;
                }

                if (mode == SettingsControlApplyMode.POST_PING_FETCH)
                {
                    // Ping / force-refresh already decided control — just record the snapshot id.
                    result.IsPanicModeActivated = _isPanicModeActive;
                    return result;
                }

                // APPLY: latch panic / refresh from sdkMetaInfo on this snapshot.
                var resolved = ResolveSettingsControlTimestamps(rawSettings);
                ApplyPanicModeFromSettingsSdkMeta(resolved, result);
                ApplyForcedRefreshSignalFromSettingsSdkMeta(resolved, result);
                result.IsPanicModeActivated = _isPanicModeActive;
            }

            return result;
        }

        /// <summary>
        /// Applies panic / force-refresh from a DaCDN collect or batch-events JSON body.
        /// A null or key-less body is treated as disable mode OFF.
        /// </summary>
        /// <param name="data">Parsed body; <c>null</c> means no control payload (disable mode OFF).</param>
        /// <returns>Panic latch and whether a settings refresh should run.</returns>
        public SettingsControlResult ApplyCollectControlPayload(Dictionary<string, object> data)
        {
            var result = new SettingsControlResult();

            lock (_lock)
            {
                bool wasPanicActive = _isPanicModeActive;
                result.IsPanicModeActivated = wasPanicActive;

                // Missing body → OFF, but keep lastPanicTimestamp so older tokens cannot re-arm.
                if (data == null)
                {
                    if (wasPanicActive)
                    {
                        SetPanicLatch(false);
                        result.ShouldTriggerForceRefresh = true;
                        result.IsRefreshFromPanicClear = true;
                        LogInfo("PANIC_MODE_CLEARED_VIA_RESPONSE", null);
                        result.IsPanicModeActivated = false;
                    }
                    return result;
                }

                bool hasPanicProp = data.ContainsKey(SdkControlWireKeys.PANIC_MODE_TIMESTAMP);
                bool hasRefreshProp = data.ContainsKey(SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP);

                // Collect echoes often carry only d; batch replies expose ev. No control keys → OFF.
                bool isStandardCollectResponse = data.ContainsKey("d") || data.ContainsKey("ev");
                if (isStandardCollectResponse && !hasPanicProp && !hasRefreshProp)
                {
                    SetPanicLatch(false);
                    if (wasPanicActive)
                    {
                        result.ShouldTriggerForceRefresh = true;
                        result.IsRefreshFromPanicClear = true;
                        LogInfo("PANIC_MODE_CLEARED_VIA_RESPONSE", null);
                    }
                    result.IsPanicModeActivated = _isPanicModeActive;
                    return result;
                }

                ApplyPanicFromCollect(data, hasPanicProp, wasPanicActive);
                ApplyForcedRefreshSignalFromDaCdnPayload(data, hasRefreshProp, result);

                // Clearing panic from ON also kicks a settings refresh.
                if (wasPanicActive && !_isPanicModeActive)
                {
                    result.ShouldTriggerForceRefresh = true;
                    result.IsRefreshFromPanicClear = true;
                }

                result.IsPanicModeActivated = _isPanicModeActive;
            }

            return result;
        }

        /// <summary>
        /// Returns whether this settings snapshot may be applied, or should be rejected as stale/duplicate.
        /// </summary>
        /// <param name="settings">Settings document with <c>lastUpdatedOn</c> or <c>version</c>.</param>
        /// <returns><c>true</c> if campaigns may be applied; <c>false</c> if older or duplicate.</returns>
        public bool ShouldApplySettingsSnapshot(Dictionary<string, object> settings)
        {
            string snapshotTimestamp = settings == null ? null : ResolveSnapshotToken(settings);
            lock (_lock)
            {
                if (snapshotTimestamp == null)
                {
                    // No usable id: allow only before a real snapshot has been applied.
                    return _lastSettingsTimestamp == null;
                }
                return !IsStaleControlTimestamp(snapshotTimestamp, _lastSettingsTimestamp);
            }
        }

        /// <summary>
        /// Atomically acquires the forced-refresh mutex so only one refresh runs at a time.
        /// </summary>
        /// <returns><c>true</c> if this caller may start a refresh; <c>false</c> if one is already in progress.</returns>
        public bool TryStartRefresh()
        {
            lock (_lock)
            {
                if (_isForcedSettingsRefreshInProgress) return false;
                _isForcedSettingsRefreshInProgress = true;
                return true;
            }
        }

        /// <summary>
        /// Releases the forced-refresh mutex and logs completion (or re-enabled after panic clear).
        /// </summary>
        /// <param name="isRefreshFromPanicClear">When <c>true</c>, logs SDK re-enabled only if panic is still off.</param>
        /// <returns>void</returns>
        public void FinishRefresh(bool isRefreshFromPanicClear = false)
        {
            lock (_lock)
            {
                if (_isForcedSettingsRefreshInProgress)
                {
                    if (isRefreshFromPanicClear)
                    {
                        // Don't claim enabled if the post-refresh snapshot re-latched panic.
                        if (!_isPanicModeActive)
                            LogInfo("SDK_REENABLED", null);
                    }
                    else
                    {
                        LogInfo("FORCE_REFRESH_COMPLETED", null);
                    }
                }
                _isForcedSettingsRefreshInProgress = false;
            }
        }

        /// <summary>
        /// Atomically acquires the panic-clear confirmation mutex (control ping in flight).
        /// </summary>
        /// <returns><c>true</c> if confirmation may proceed; <c>false</c> if one is already in progress.</returns>
        public bool TryStartPanicClearConfirmation()
        {
            lock (_lock)
            {
                if (_isPanicClearConfirmationInProgress) return false;
                _isPanicClearConfirmationInProgress = true;
                return true;
            }
        }

        /// <summary>
        /// Releases the panic-clear confirmation mutex after the control ping finishes or aborts.
        /// </summary>
        /// <returns>void</returns>
        public void FinishPanicClearConfirmation()
        {
            lock (_lock)
            {
                _isPanicClearConfirmationInProgress = false;
            }
        }

        /// <summary>
        /// Updates the panic latch from settings <c>sdkMetaInfo.panic</c>.
        /// If currently ON and this snapshot says OFF, defers clear until DaCDN confirms via ping.
        /// </summary>
        /// <param name="resolved">Declarations and raw values from <c>sdkMetaInfo</c>.</param>
        /// <param name="result">Mutable result; may set <see cref="SettingsControlResult.NeedsCollectPingConfirmation"/>.</param>
        /// <returns>void</returns>
        private void ApplyPanicModeFromSettingsSdkMeta(
            ResolvedSettingsControlTimestamps resolved,
            SettingsControlResult result)
        {
            bool wasPanicActive = _isPanicModeActive;

            if (!resolved.HasPanicTimestampDeclared)
            {
                if (wasPanicActive)
                {
                    // Settings say OFF while DaCDN may still say ON — confirm via collect ping.
                    result.NeedsCollectPingConfirmation = true;
                    return;
                }
                SetPanicLatch(false);
                return;
            }

            string panicTs = NormalizeTimestamp(resolved.PanicTimestampRaw);
            if (panicTs != null)
            {
                // Same/older token: ignore so we don't re-log or re-fire the discard hook.
                if (IsStaleControlTimestamp(panicTs, _lastPanicTimestamp))
                    return;

                SetPanicLatch(true);
                if (wasPanicActive && _lastPanicTimestamp != panicTs)
                {
                    LogInfo("PANIC_MODE_TIMESTAMP_UPDATED",
                        new Dictionary<string, string> { { "panicTs", panicTs } });
                }

                _lastPanicTimestamp = panicTs;
                if (!wasPanicActive)
                {
                    LogInfo("PANIC_MODE_ACTIVATED",
                        new Dictionary<string, string> { { "panicTs", panicTs } });
                }
                NotifyPanicActivated(wasPanicActive);
            }
            else if (wasPanicActive)
            {
                // Declared but unusable value while ON — wait for DaCDN confirmation.
                result.NeedsCollectPingConfirmation = true;
            }
            else
            {
                SetPanicLatch(false);
            }
        }

        /// <summary>
        /// Triggers forced-refresh when settings <c>sdkMetaInfo.refresh</c> is a valid, newer token.
        /// Same/older tokens are ignored.
        /// </summary>
        /// <param name="resolved">Declarations and raw values from <c>sdkMetaInfo</c>.</param>
        /// <param name="result">Mutable result; may set <see cref="SettingsControlResult.ShouldTriggerForceRefresh"/>.</param>
        /// <returns>void</returns>
        private void ApplyForcedRefreshSignalFromSettingsSdkMeta(
            ResolvedSettingsControlTimestamps resolved,
            SettingsControlResult result)
        {
            if (!resolved.HasRefreshTimestampDeclared) return;

            string refreshToken = NormalizeTimestamp(resolved.RefreshTimestampRaw);
            if (refreshToken == null) return;

            // Already handled this (or a newer) refresh token — skip.
            if (IsStaleControlTimestamp(refreshToken, _lastForceRefreshTimestamp))
                return;

            _lastForceRefreshTimestamp = refreshToken;
            result.ShouldTriggerForceRefresh = true;
            LogInfo("FORCE_REFRESH_TRIGGERED", new Dictionary<string, string>
            {
                { "source", "settings" },
                { "refreshTs", refreshToken }
            });
        }

        /// <summary>
        /// Updates the panic latch from DaCDN <c>panicMode</c>.
        /// Missing key is authoritative OFF; last seen token is kept so older values cannot re-arm.
        /// </summary>
        /// <param name="data">Parsed DaCDN body.</param>
        /// <param name="hasPanicProp"><c>true</c> when <c>panicMode</c> is present.</param>
        /// <param name="wasPanicActive">Latch state before this payload.</param>
        /// <returns>void</returns>
        private void ApplyPanicFromCollect(
            Dictionary<string, object> data,
            bool hasPanicProp,
            bool wasPanicActive)
        {
            if (!hasPanicProp)
            {
                // No panicMode key → authoritative OFF from the network response.
                SetPanicLatch(false);
                if (wasPanicActive)
                    LogInfo("PANIC_MODE_CLEARED_VIA_RESPONSE", null);
                return;
            }

            string panicTs = NormalizeTimestamp(data[SdkControlWireKeys.PANIC_MODE_TIMESTAMP]);
            if (panicTs != null)
            {
                if (IsStaleControlTimestamp(panicTs, _lastPanicTimestamp))
                    return;

                SetPanicLatch(true);
                // Already ON with a newer token — update the timestamp log only.
                if (wasPanicActive)
                {
                    LogInfo("PANIC_MODE_TIMESTAMP_UPDATED",
                        new Dictionary<string, string> { { "panicTs", panicTs } });
                }
                _lastPanicTimestamp = panicTs;
                if (!wasPanicActive)
                {
                    LogInfo("PANIC_MODE_ACTIVATED",
                        new Dictionary<string, string> { { "panicTs", panicTs } });
                }
                NotifyPanicActivated(wasPanicActive);
            }
            else
            {
                // Key present but empty/invalid — treat as OFF.
                SetPanicLatch(false);
                if (wasPanicActive)
                    LogInfo("PANIC_MODE_CLEARED_VIA_RESPONSE", null);
            }
        }

        /// <summary>
        /// Sets forced-refresh when DaCDN <c>forceRefresh</c> is newer than last seen.
        /// </summary>
        /// <param name="data">Parsed DaCDN body.</param>
        /// <param name="hasRefreshProp"><c>true</c> when <c>forceRefresh</c> is present.</param>
        /// <param name="result">Mutable result; may set <see cref="SettingsControlResult.ShouldTriggerForceRefresh"/>.</param>
        /// <returns>void</returns>
        private void ApplyForcedRefreshSignalFromDaCdnPayload(
            Dictionary<string, object> data,
            bool hasRefreshProp,
            SettingsControlResult result)
        {
            if (!hasRefreshProp) return;

            string refreshToken = NormalizeTimestamp(data[SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP]);
            if (refreshToken == null) return;

            // Same/older refresh token — do not kick another fetch.
            if (IsStaleControlTimestamp(refreshToken, _lastForceRefreshTimestamp))
                return;

            _lastForceRefreshTimestamp = refreshToken;
            result.ShouldTriggerForceRefresh = true;
            LogInfo("FORCE_REFRESH_TRIGGERED", new Dictionary<string, string>
            {
                { "source", "network response" },
                { "refreshTs", refreshToken }
            });
        }

        /// <summary>
        /// Polling never latches or extra-fetches from <c>sdkMetaInfo</c>.
        /// May only request a collector ping for a newer panic token, or ON → poll OFF.
        /// </summary>
        /// <param name="resolved">Declarations and raw values from <c>sdkMetaInfo</c>.</param>
        /// <param name="result">Mutable result; may set <see cref="SettingsControlResult.NeedsCollectPingConfirmation"/>.</param>
        /// <returns>void</returns>
        private void EvaluatePollingControlSignals(
            ResolvedSettingsControlTimestamps resolved,
            SettingsControlResult result)
        {
            string panicTimestamp = resolved.HasPanicTimestampDeclared
                ? NormalizeTimestamp(resolved.PanicTimestampRaw)
                : null;

            if (panicTimestamp != null)
            {
                // Newer panic token on poll → ping DaCDN; do not latch here.
                if (!IsStaleControlTimestamp(panicTimestamp, _lastPanicTimestamp))
                    result.NeedsCollectPingConfirmation = true;
                return;
            }

            // Poll says OFF while we are still ON — confirm clear via ping.
            if (_isPanicModeActive)
                result.NeedsCollectPingConfirmation = true;
        }

        /// <summary>
        /// Returns true when <paramref name="candidate"/> is same/older than <paramref name="lastSeen"/>.
        /// First token (no lastSeen) is never stale; numeric values compare as numbers.
        /// </summary>
        /// <param name="candidate">Incoming token.</param>
        /// <param name="lastSeen">Last accepted token, or <c>null</c>.</param>
        /// <returns><c>true</c> when <paramref name="candidate"/> must be ignored.</returns>
        private static bool IsStaleControlTimestamp(string candidate, string lastSeen)
        {
            // Nothing seen yet — first token always wins.
            if (lastSeen == null) return false;

            if (double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out double candidateNumber)
                && double.TryParse(lastSeen, NumberStyles.Float, CultureInfo.InvariantCulture, out double lastSeenNumber))
            {
                // e.g. "500" must lose to "1000" even as strings would sort the other way.
                return candidateNumber <= lastSeenNumber;
            }

            return string.Compare(candidate, lastSeen, StringComparison.Ordinal) <= 0;
        }

        /// <summary>
        /// Reads panic / refresh timestamps from <c>sdkMetaInfo</c> only (ignores root DaCDN keys).
        /// </summary>
        /// <param name="settings">Settings document.</param>
        /// <returns>Declared panic/refresh keys and raw values under <c>sdkMetaInfo</c>.</returns>
        private static ResolvedSettingsControlTimestamps ResolveSettingsControlTimestamps(
            Dictionary<string, object> settings)
        {
            var resolved = new ResolvedSettingsControlTimestamps();
            if (settings == null || !settings.TryGetValue("sdkMetaInfo", out var metaObj) || metaObj == null)
                return resolved;

            // Accept both Dictionary and JObject shapes from different parsers.
            Dictionary<string, object> sdkMeta = null;
            if (metaObj is Dictionary<string, object> metaDict)
                sdkMeta = metaDict;
            else if (metaObj is Newtonsoft.Json.Linq.JObject jObj)
                sdkMeta = jObj.ToObject<Dictionary<string, object>>();

            if (sdkMeta == null) return resolved;

            resolved.HasPanicTimestampDeclared = sdkMeta.ContainsKey(SdkControlWireKeys.SETTINGS_SDK_META_PANIC_TIMESTAMP);
            resolved.HasRefreshTimestampDeclared = sdkMeta.ContainsKey(SdkControlWireKeys.SETTINGS_SDK_META_REFRESH_TIMESTAMP);
            if (resolved.HasPanicTimestampDeclared)
                resolved.PanicTimestampRaw = sdkMeta[SdkControlWireKeys.SETTINGS_SDK_META_PANIC_TIMESTAMP];
            if (resolved.HasRefreshTimestampDeclared)
                resolved.RefreshTimestampRaw = sdkMeta[SdkControlWireKeys.SETTINGS_SDK_META_REFRESH_TIMESTAMP];
            return resolved;
        }

        /// <summary>
        /// Derives snapshot identity from <c>lastUpdatedOn</c>, then <c>version</c>.
        /// A present but empty <c>lastUpdatedOn</c> does not fall through to <c>version</c>.
        /// </summary>
        /// <param name="rawSettings">Parsed settings JSON.</param>
        /// <returns>Canonical token, or <c>null</c> when neither field is usable.</returns>
        private static string ResolveSnapshotToken(Dictionary<string, object> rawSettings)
        {
            // Non-null lastUpdatedOn wins even when empty — only null falls through to version.
            if (rawSettings.TryGetValue("lastUpdatedOn", out var lastUpdatedObj) && lastUpdatedObj != null)
                return NormalizeTimestamp(lastUpdatedObj);

            if (rawSettings.TryGetValue("version", out var versionObj))
                return NormalizeTimestamp(versionObj);
            return null;
        }

        /// <summary>
        /// Coerces a JSON scalar into a comparable non-empty string token.
        /// </summary>
        /// <param name="value">Raw panic, refresh, or snapshot value.</param>
        /// <returns>Trimmed token, or <c>null</c> when absent, empty, or non-scalar.</returns>
        internal static string NormalizeTimestamp(object value)
        {
            if (value == null) return null;

            if (value is string s)
            {
                var trimmed = s.Trim();
                return trimmed.Length > 0 ? trimmed : null;
            }

            // Keep integer-like tokens stable across cultures.
            if (value is int i) return i.ToString(CultureInfo.InvariantCulture);
            if (value is long l) return l.ToString(CultureInfo.InvariantCulture);
            if (value is double d)
            {
                if (double.IsNaN(d) || double.IsInfinity(d)) return null;
                return d.ToString("R", CultureInfo.InvariantCulture);
            }
            if (value is float f)
            {
                if (float.IsNaN(f) || float.IsInfinity(f)) return null;
                return f.ToString("R", CultureInfo.InvariantCulture);
            }
            if (value is decimal dec) return dec.ToString(CultureInfo.InvariantCulture);

            // Non-scalar JSON (objects/arrays) cannot be a control token.
            return null;
        }

        /// <summary>
        /// Fires the discard-queue hook only on the off → on latch.
        /// </summary>
        /// <param name="wasPanicModeActive">Latch state before this payload.</param>
        /// <returns>void</returns>
        private void NotifyPanicActivated(bool wasPanicModeActive)
        {
            // Already ON, or somehow still OFF — nothing to notify.
            if (wasPanicModeActive || !_isPanicModeActive) return;
            _onPanicActivated?.Invoke();
        }

        /// <summary>
        /// Updates the panic latch and notifies <see cref="SetOnPanicChanged"/> when the value changes.
        /// Caller must hold <see cref="_lock"/>.
        /// </summary>
        /// <param name="isPanicModeActive">Whether panic mode should be latched on.</param>
        private void SetPanicLatch(bool isPanicModeActive)
        {
            if (_isPanicModeActive == isPanicModeActive)
            {
                return;
            }

            _isPanicModeActive = isPanicModeActive;
            _onPanicChanged?.Invoke(isPanicModeActive);
        }

        /// <summary>
        /// Logs an info message when the logger is initialized; no-ops in isolated unit tests.
        /// </summary>
        /// <param name="key">Message key in <c>info-messages.json</c>.</param>
        /// <param name="map">Optional template substitutions.</param>
        /// <returns>void</returns>
        private static void LogInfo(string key, Dictionary<string, string> map)
        {
            if (LoggerService.InfoMessages == null) return;
            LoggerService.Log(LogLevelEnum.INFO, key, map);
        }

        /// <summary>
        /// Declarations and raw values read from <c>settings.sdkMetaInfo</c> only.
        /// </summary>
        private class ResolvedSettingsControlTimestamps
        {
            public bool HasPanicTimestampDeclared { get; set; }
            public object PanicTimestampRaw { get; set; }
            public bool HasRefreshTimestampDeclared { get; set; }
            public object RefreshTimestampRaw { get; set; }
        }
    }
}
