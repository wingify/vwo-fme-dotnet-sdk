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
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WingifyFmeSdk.Api;
using WingifyFmeSdk.Models;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Utils;
using WingifyFmeSdk.Models.Schemas;
using System.Linq;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Enums;
using System.Threading.Tasks;

namespace WingifyFmeSdk
{
    public class WingifyClient
    {
        private static WingifyClient vwoClientInstance;
        private Settings processedSettings;
        public string Settings { get; private set; }
        private WingifyInitOptions options;
        private bool isAliasingEnabled;
        public static JsonSerializerSettings JsonSerializerSettings = new JsonSerializerSettings
        {
            MissingMemberHandling = MissingMemberHandling.Ignore
        };
        private BatchEventQueue batchEventQueue;
        private WingifyBuilder vwoBuilder;
        private readonly PanicModeForcedRefreshControlService panicControl = new PanicModeForcedRefreshControlService();
        
        public BatchEventQueue BatchEventQueue
        {
            get { return batchEventQueue; }
            set { batchEventQueue = value; }
        }

        /// <summary>
        /// Constructor to initialize the WingifyClient
        /// </summary>
        /// <param name="settings">Settings JSON string</param>
        /// <param name="options">WingifyInitOptions object</param>
        /// <returns> WingifyClient object</returns>
        public WingifyClient(string settings, WingifyInitOptions options, WingifyBuilder vwoBuilder)
        {
            try
            {
                this.options = options;
                this.vwoBuilder = vwoBuilder;
                this.isAliasingEnabled = options.IsAliasingEnabled;
                // Discard the batch queue immediately if panic latches off → on (TTS-3132).
                this.panicControl.SetOnPanicActivated(HandlePanicActivated);
                if (settings == null)
                {
                    vwoClientInstance = this;
                    return;
                }
                this.Settings = settings;
                this.processedSettings = JsonConvert.DeserializeObject<Settings>(settings, JsonSerializerSettings);
                SettingsUtil.ProcessSettings(this.processedSettings);
                // Init URL version with collection prefix
                UrlService.Init(this.processedSettings.CollectionPrefix);
                // Init SDKMetaUtil and set SDK version
                LoggerService.Log(LogLevelEnum.INFO, "CLIENT_INITIALIZED", null);

                // Apply panic-mode / force-refresh signals from the initial settings snapshot.
                HandleSettingsControlFlags(settings, SettingsControlApplyMode.APPLY);

                vwoClientInstance = this;
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("ERROR_PARSING_SETTINGS", new Dictionary<string, string> { { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.INIT.GetValue() } });
            }
        }

        /// <summary>
        /// Returns this client's panic / force-refresh control service.
        /// </summary>
        /// <returns>The per-client <see cref="PanicModeForcedRefreshControlService"/> instance.</returns>
        public PanicModeForcedRefreshControlService GetPanicModeForcedRefreshControlService()
        {
            return panicControl;
        }

        /// <summary>
        /// Returns whether disable mode is latched on for this client.
        /// </summary>
        /// <returns><c>true</c> when client-facing APIs must be blocked.</returns>
        public bool IsPanicModeActivated()
        {
            return panicControl.IsPanicModeActivated();
        }

        /// <summary>
        /// Returns the current client's control service, or <c>null</c> before init.
        /// </summary>
        /// <returns>The active client's service, or <c>null</c>.</returns>
        internal static PanicModeForcedRefreshControlService GetCurrentPanicService()
        {
            return vwoClientInstance?.panicControl;
        }

        /// <summary>
        /// This method is used to update the settings
        /// </summary>
        /// <param name="newSettings">New settings to be updated</param>
        /// <param name="isRefreshFromPanicClear">When true, suppresses the settings-updated info log.</param>
        /// <param name="controlApplyMode">How this snapshot was obtained. Defaults from <paramref name="isRefreshFromPanicClear"/>.</param>
        /// <returns>void</returns>
        public void UpdateSettings(
            string newSettings,
            bool isRefreshFromPanicClear = false,
            SettingsControlApplyMode? controlApplyMode = null)
        {
            try
            {
                var candidateSettings = JsonConvert.DeserializeObject<Settings>(newSettings, JsonSerializerSettings);
                // Invalid schema must not replace campaigns or apply panic / force-refresh (Node parity).
                if (candidateSettings == null || !new SettingsSchema().IsSettingsValid(candidateSettings))
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.INIT.GetValue() } }, false);
                    return;
                }

                var rawDict = JsonConvert.DeserializeObject<Dictionary<string, object>>(newSettings);
                // Reject older/duplicate snapshots before campaigns are applied (TTS-3135).
                if (rawDict != null && !panicControl.ShouldApplySettingsSnapshot(rawDict))
                {
                    string timestamp = rawDict.ContainsKey("lastUpdatedOn")
                        ? Convert.ToString(rawDict["lastUpdatedOn"])
                        : Convert.ToString(rawDict.ContainsKey("version") ? rawDict["version"] : null);
                    LoggerService.Log(LogLevelEnum.INFO, "SETTINGS_UPDATE_SKIPPED_STALE",
                        new Dictionary<string, string> { { "timestamp", timestamp ?? string.Empty } });
                    return;
                }

                this.processedSettings = candidateSettings;
                SettingsUtil.ProcessSettings(this.processedSettings);
                if (!isRefreshFromPanicClear)
                {
                    // Panic-clear refresh uses SDK_REENABLED instead of this log.
                    LoggerService.Log(LogLevelEnum.INFO, "SETTINGS_UPDATED_SUCCESSFULLY", null);
                }

                var resolvedMode = controlApplyMode
                    ?? (isRefreshFromPanicClear
                        ? SettingsControlApplyMode.POST_PING_FETCH
                        : SettingsControlApplyMode.APPLY);
                HandleSettingsControlFlags(newSettings, resolvedMode);
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("ERROR_UPDATING_SETTINGS", new Dictionary<string, string> { { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.INIT.GetValue() } }, false);
            }
        }

        /// <summary>
        /// This method is used to update the settings.
        /// </summary>
        /// <param name="isViaWebhook">Boolean value to indicate if the settings are being fetched via webhook</param>
        /// <param name="isRefreshFromPanicClear">When true, suppresses the settings-updated info log.</param>
        /// <param name="controlApplyMode">How the fetched snapshot should apply control. Defaults from <paramref name="isRefreshFromPanicClear"/>.</param>
        /// <returns>Updated settings in JSON string format</returns>
        public string UpdateSettings(
            bool isViaWebhook,
            bool isRefreshFromPanicClear = false,
            SettingsControlApplyMode? controlApplyMode = null)
        {
            string apiName = "updateSettings";
            try
            {
                // Fetch the new settings from the server based on the webhook flag
                this.Settings = SettingsManager.GetInstance().FetchSettings(isViaWebhook);
                UpdateSettings(this.Settings, isRefreshFromPanicClear, controlApplyMode);
                return this.Settings;
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("SETTINGS_FETCH_FAILED", new Dictionary<string, string> { { "apiName", apiName }, { "isViaWebhook", isViaWebhook.ToString() }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.INIT.GetValue() } });
                return null;
            }
        }

        /// <summary>
        /// Deserializes the raw settings JSON and feeds it into this client's
        /// <see cref="PanicModeForcedRefreshControlService"/>. Forced refresh is kicked off
        /// asynchronously so the calling thread is never blocked.
        /// </summary>
        /// <param name="rawSettingsJson">Raw settings JSON string from init, polling, or webhook.</param>
        /// <param name="mode">How this snapshot was obtained.</param>
        /// <returns>void</returns>
        private void HandleSettingsControlFlags(string rawSettingsJson, SettingsControlApplyMode mode)
        {
            if (string.IsNullOrEmpty(rawSettingsJson)) return;
            try
            {
                var rawDict = JsonConvert.DeserializeObject<Dictionary<string, object>>(rawSettingsJson);
                if (rawDict == null) return;

                var result = panicControl.ApplySettingsControl(rawDict, mode);

                if (result.NeedsCollectPingConfirmation)
                {
                    // Settings/polling are not trusted for on/off — ping DaCDN to confirm.
                    Task.Run(() => ConfirmControlViaCollectPing());
                }

                if (!result.ShouldTriggerForceRefresh || !panicControl.TryStartRefresh()) return;

                bool isRefreshFromPanicClear = result.IsRefreshFromPanicClear;
                Task.Run(() =>
                {
                    try
                    {
                        UpdateSettings(true, isRefreshFromPanicClear, SettingsControlApplyMode.POST_PING_FETCH);
                    }
                    finally
                    {
                        panicControl.FinishRefresh(isRefreshFromPanicClear);
                    }
                });
            }
            catch (Exception ex)
            {
                LogManager.GetInstance().ErrorLog(
                    "ERROR_UPDATING_SETTINGS",
                    new Dictionary<string, string> { { "err", FunctionUtil.GetFormattedErrorMessage(ex) } },
                    new Dictionary<string, object> { { "an", "handleSettingsControlFlags" } },
                    false);
            }
        }

        /// <summary>
        /// Confirms panic with a control ping. DaCDN is the source of truth.
        /// </summary>
        /// <returns>void</returns>
        private void ConfirmControlViaCollectPing()
        {
            if (!panicControl.TryStartPanicClearConfirmation())
                return;

            try
            {
                var settingsManager = SettingsManager.GetInstance();
                if (settingsManager?.AccountId == null || string.IsNullOrEmpty(settingsManager.SdkKey))
                    return;

                // Use account/sdk composite ID — same pattern as other internal collect calls.
                string userId = $"{settingsManager.AccountId}_{settingsManager.SdkKey}";
                string uuid = UUIDUtils.GetUUID(userId, settingsManager.AccountId.ToString());
                NetworkUtil.SendPanicCollectHeartbeatRequest(this.processedSettings, uuid, userId);
            }
            catch
            {
                // Fail-safe: keep the current latch when confirmation ping fails.
            }
            finally
            {
                panicControl.FinishPanicClearConfirmation();
            }
        }

        /// <summary>
        /// Discards queued events when panic latches from off to on (TTS-3132).
        /// </summary>
        /// <returns>void</returns>
        private void HandlePanicActivated()
        {
            if (batchEventQueue == null) return;
            int discardedCount = batchEventQueue.DiscardQueuedEvents();
            if (discardedCount > 0)
            {
                LoggerService.Log(LogLevelEnum.INFO, "EVENTS_DISCARDED_DUE_TO_PANIC_MODE",
                    new Dictionary<string, string> { { "count", discardedCount.ToString() } });
            }
        }

        /// <summary>
        /// Resolves the hashed SDK UUID for a user id.
        /// </summary>
        /// <param name="userId">Human-readable user id.</param>
        /// <returns>Hashed UUID, or the raw id when account id is unavailable.</returns>
        private static string ResolveHeartbeatUuid(string userId)
        {
            var accountId = SettingsManager.GetInstance()?.AccountId;
            if (accountId == null || string.IsNullOrEmpty(userId)) return userId;
            return UUIDUtils.GetUUID(userId, accountId.ToString());
        }

        /// <summary>
        /// Logs that an API is blocked and sends a hashed collect-control ping.
        /// </summary>
        /// <param name="apiName">Blocked API name for the log.</param>
        /// <param name="userId">Human-readable user id.</param>
        /// <param name="sessionId">Optional session id to forward on the ping.</param>
        /// <returns>void</returns>
        private void BlockApiAndSendCollectPing(string apiName, string userId, long? sessionId = null)
        {
            LoggerService.Log(LogLevelEnum.INFO, "API_BLOCKED_BY_PANIC_MODE",
                new Dictionary<string, string> { { "apiName", apiName } });
            NetworkUtil.SendPanicCollectHeartbeatRequest(
                this.processedSettings,
                ResolveHeartbeatUuid(userId),
                userId,
                sessionId);
        }

        /// <summary>
        /// Static method to get the WingifyClient instance
        /// </summary>
        /// <returns>WingifyClient instance</returns>
        public static WingifyClient GetInstance()
        {
            return vwoClientInstance;
        }

        /// <summary>
        /// This method is used to get the flag value for the given feature key
        /// </summary>
        /// <param name="featureKey">Feature key for which the flag value is to be fetched</param>
        /// <param name="context">User context</param>
        /// <returns>GetFlag object containing the flag values</returns>
        public GetFlag GetFlag(string featureKey, WingifyContext context)
        {
            string apiName = "getFlag";
            var getFlag = new GetFlag();
            string uuid = null;
            long? sessionId = null;
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });
                var hooksManager = new HooksManager(this.options.Integrations);
                if (context == null || string.IsNullOrEmpty(context.Id))
                {
                    getFlag.SetIsEnabled(false);
                    throw new ArgumentException("User ID is required");
                }

                sessionId = context.SessionId ?? FunctionUtil.GetCurrentUnixTimestamp();
                context.SessionId = sessionId;
                getFlag.SetSessionId(sessionId);

                if (this.processedSettings == null)
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } }, false);
                    getFlag.SetIsEnabled(false);
                    return getFlag;
                }

                // Resolve from the original id before feature-key and bucketing checks.
                // A later failure still returns this UUID. UseIdForWeb rejection leaves it null.
                uuid = GetUUIDFromContext(context, apiName);
                context.VwoUuid = uuid;
                getFlag.SetUUID(uuid);

                if (string.IsNullOrEmpty(featureKey))
                {
                    getFlag.SetIsEnabled(false);
                    throw new ArgumentException("Feature Key is required");
                }

                if (!new SettingsSchema().IsSettingsValid(this.processedSettings))
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } }, false);
                    getFlag.SetIsEnabled(false);
                    return getFlag;
                }

                // Block getFlag after validation if panic mode is activated; send collect ping.
                if (panicControl.IsPanicModeActivated())
                {
                    BlockApiAndSendCollectPing(apiName, context.Id, context.GetSessionId());
                    getFlag.SetIsEnabled(false);
                    return getFlag;
                }
                
                //Get userId using UserIdUtil if aliasing is enabled and gateway service is provided
                string originalId = context.Id;
                string userId = UserIdUtil.GetUserId(context.Id, this.isAliasingEnabled);
                context.Id = userId;
                if (userId != originalId)
                {
                    uuid = GetUUIDFromContext(context, apiName);
                }
                context.VwoUuid = uuid;
                getFlag.SetUUID(uuid);
                  
                // Check if "bucketingSeed" is present in the context and handle validation
                if(context.BucketingSeed != null)
                {
                    if (!DataTypeUtil.IsString(context.BucketingSeed) || string.IsNullOrWhiteSpace(context.BucketingSeed))
                    {
                        LogManager.GetInstance().ErrorLog("INVALID_BUCKETING_SEED", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } }, false);
                        context.BucketingSeed = null;
                    }
                }

                return GetFlagAPI.GetFlag(featureKey, this.processedSettings, context, hooksManager);
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", apiName }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } });
                getFlag.SetIsEnabled(false);
                getFlag.SetUUID(uuid);
                getFlag.SetSessionId(sessionId ?? context?.SessionId ?? FunctionUtil.GetCurrentUnixTimestamp());
                return getFlag;
            }
        }

        /// <summary>
        /// This method is used to track the event
        /// </summary>
        /// <param name="eventName">Event name to be tracked</param>
        /// <param name="context">User context</param>
        /// <param name="eventProperties">Event properties to be sent for the event</param>
        /// <returns>Map containing the event name and its status</returns>
        private Dictionary<string, bool> Track(string eventName, WingifyContext context, Dictionary<string, object> eventProperties)
        {
            string apiName = "trackEvent";
            var resultMap = new Dictionary<string, bool>();
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });
                var hooksManager = new HooksManager(this.options.Integrations);
                if (!DataTypeUtil.IsString(eventName))
                {
                    LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", "eventName" }, { "type", DataTypeUtil.GetType(eventName) }, { "correctType", "String" } }, new Dictionary<string, object> { { "an", ApiEnum.TRACK.GetValue() } }, false);
                    throw new ArgumentException("TypeError: Event-name should be a string");
                }

                if (context == null || string.IsNullOrEmpty(context.Id))
                {
                    LogManager.GetInstance().ErrorLog("API_CONTEXT_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.TRACK.GetValue() } }, false);
                    throw new ArgumentException("User ID is required");
                }

                if (this.processedSettings == null || !new SettingsSchema().IsSettingsValid(this.processedSettings))
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.TRACK.GetValue() } }, false);
                    resultMap[eventName] = false;
                    return resultMap;
                }

                // Block track after validation if panic mode is activated; send collect ping.
                if (panicControl.IsPanicModeActivated())
                {
                    BlockApiAndSendCollectPing(apiName, context.Id, context.GetSessionId());
                    resultMap[eventName] = false;
                    return resultMap;
                }

                // Resolve once, after aliasing, so UseIdForWeb is checked against the aliased id
                string userId = UserIdUtil.GetUserId(context.Id, this.isAliasingEnabled);
                context.Id = userId;
                context.VwoUuid = GetUUIDFromContext(context, apiName);

                bool result = TrackEventAPI.Track(this.processedSettings, eventName, context, eventProperties, hooksManager);
                resultMap[eventName] = result;
                return resultMap;
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", apiName }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.TRACK.GetValue() } });
                resultMap[eventName] = false;
                return resultMap;
            }
        }

        /// <summary>
        /// Overloaded function if event properties need to be passed
        /// calls track method to track the event
        /// </summary>
        /// <param name="eventName">Event name to be tracked</param>
        /// <param name="context">User context</param>
        /// <param name="eventProperties">Event properties to be sent for the event</param>
        /// <returns>Map containing the event name and its status</returns>
        public Dictionary<string, bool> TrackEvent(string eventName, WingifyContext context, Dictionary<string, object> eventProperties)
        {
            return Track(eventName, context, eventProperties);
        }

        /// <summary>
        /// Overloaded function when no event properties are required
        /// </summary>
        /// <param name="eventName">Event name to be tracked</param>
        /// <param name="context">User context</param>
        /// <returns>Map containing the event name and its status</returns>
        public Dictionary<string, bool> TrackEvent(string eventName, WingifyContext context)
        {
            return Track(eventName, context, new Dictionary<string, object>());
        }

        /// <summary>
        /// Sets an attribute for a user in the context provided.
        /// This method validates the types of the inputs before proceeding with the API call.
        /// </summary>
        /// <param name="attributeKey">The key of the attribute to set</param>
        /// <param name="attributeValue">The value of the attribute to set</param>
        /// <param name="context">User context</param>
        public void SetAttribute(string attributeKey, dynamic attributeValue, WingifyContext context = null)
        {
            string apiName = "setAttribute";
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });
                if (!DataTypeUtil.IsString(attributeKey))
                {
                    LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", "attributeKey" }, { "type", DataTypeUtil.GetType(attributeKey) }, { "correctType", "String" } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    throw new ArgumentException("TypeError: attributeKey should be a string");
                }

                // Only string, int, and bool are supported attribute value types; float, double are intentionally rejected
                if (!(attributeValue is string || attributeValue is int || attributeValue is bool))
                {
                    LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", "attributeValue" }, { "type", DataTypeUtil.GetType((object)attributeValue) }, { "correctType", "String, Number, Boolean" } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    throw new ArgumentException("TypeError: attributeValue should be a string, integer, or boolean");
                }

                if (context == null || string.IsNullOrEmpty(context.Id))
                {
                    LogManager.GetInstance().ErrorLog("API_CONTEXT_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    throw new ArgumentException("Invalid Context");
                }

                if (this.processedSettings == null || !new SettingsSchema().IsSettingsValid(this.processedSettings))
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    return;
                }

                // Block setAttribute after validation if panic mode is activated; send collect ping.
                if (panicControl.IsPanicModeActivated())
                {
                    BlockApiAndSendCollectPing(apiName, context.Id, context.GetSessionId());
                    return;
                }

                string userId = UserIdUtil.GetUserId(context.Id, this.isAliasingEnabled);
                context.Id = userId;
                context.VwoUuid = GetUUIDFromContext(context, apiName);

                SetAttributeAPI.SetAttribute(this.processedSettings, attributeKey, attributeValue, context);
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", apiName }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } });
            }
        }

        /// <summary>
        /// Sets multiple attributes for a user in the context provided.
        /// This method validates the types of the inputs before proceeding with the API call.
        /// </summary>
        /// <param name="attributes">A dictionary of attributes</param>
        /// <param name="context">User context</param>
        public void SetAttribute(Dictionary<string, dynamic> attributes, WingifyContext context)
        {
            string apiName = "setAttribute";
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });

                // Validate input parameters
                if (attributes == null || attributes.Count == 0)
                {
                    LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", "attributes" }, { "type", "a null or empty attributes dictionary" }, { "correctType", "a non-empty dictionary" } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                }


                // Iterate over each attribute and validate its type
                foreach (var attribute in attributes)
                {
                    string key = attribute.Key;
                    var value = attribute.Value;

                    // Only string, int, and bool are supported attribute value types; float, double are intentionally rejected
                    if (!(value is string || value is int || value is bool))
                    {
                        LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", key }, { "type", value?.GetType().ToString() ?? "null" }, { "correctType", "string, int, bool" } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);

                        throw new ArgumentException($"Invalid attribute type for key \"{key}\". Expected string, int, or bool, but got {value?.GetType()}");
                    }

                    // Reject arrays and complex objects explicitly
                    if (value is Array || (value is object && !(value is string || value is int || value is bool)))
                    {
                        LogManager.GetInstance().ErrorLog("API_INVALID_PARAM", new Dictionary<string, string> { { "apiName", apiName }, { "key", key }, { "type", value?.GetType().ToString() ?? "null" }, { "correctType", "string, int, bool" } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);

                        throw new ArgumentException($"Invalid attribute value for key \"{key}\". Arrays and complex objects are not supported.");
                    }
                }

                if (context == null || string.IsNullOrEmpty(context.Id))
                {
                    LogManager.GetInstance().ErrorLog("API_CONTEXT_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    throw new ArgumentException("Invalid Context");
                }

                if (this.processedSettings == null || !new SettingsSchema().IsSettingsValid(this.processedSettings))
                {
                    LogManager.GetInstance().ErrorLog("SETTINGS_SCHEMA_INVALID", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } }, false);
                    return;
                }

                // Block setAttribute after validation if panic mode is activated; send collect ping.
                if (panicControl.IsPanicModeActivated())
                {
                    BlockApiAndSendCollectPing(apiName, context.Id, context.GetSessionId());
                    return;
                }

                string userId = UserIdUtil.GetUserId(context.Id, this.isAliasingEnabled);
                context.Id = userId;
                context.VwoUuid = GetUUIDFromContext(context, apiName);

                SetAttributeAPI.SetAttribute(this.processedSettings, attributes, context);
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", apiName }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.SET_ATTRIBUTE.GetValue() } });
            }
        }

        /// <summary>
        /// Sets alias for a given user ID or context
        /// </summary>
        /// <param name="contextOrUserId">The context containing user ID or the user ID directly</param>
        /// <param name="aliasId">The alias identifier to set</param>
        /// <returns>True if successful, false otherwise</returns>
        public bool SetAlias(object contextOrUserId, string aliasId)
        {
            string apiName = ApiEnum.SET_ALIAS.GetValue();
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });

                if (!this.isAliasingEnabled)
                {
                    LoggerService.Log(LogLevelEnum.ERROR, "Aliasing is not enabled.");
                    return false;
                }

                if (!SettingsManager.GetInstance().isGatewayServiceProvided)
                {
                    LoggerService.Log(LogLevelEnum.ERROR, "Gateway URL is not provided.");
                    return false;
                }

                if (aliasId == null || aliasId == "")
                {
                    LoggerService.Log(LogLevelEnum.ERROR, "TypeError: Invalid aliasId");
                    throw new ArgumentException("TypeError: Invalid aliasId");
                }

                // trim aliasId before going forward
                aliasId = aliasId.Trim();

                string userId = null;

                if (contextOrUserId is string)
                {
                    var userIdStr = contextOrUserId as string;
                    if (string.IsNullOrEmpty(userIdStr))
                    {
                        LoggerService.Log(LogLevelEnum.ERROR, "Invalid userId passed to setAlias API.");
                        throw new ArgumentException("TypeError: Invalid userId");
                    }

                    if (userIdStr == aliasId)
                    {
                        LoggerService.Log(LogLevelEnum.ERROR, "UserId and aliasId cannot be the same.");
                        return false;
                    }

                    userId = userIdStr.Trim();
                }
                else if (contextOrUserId is WingifyContext)
                {
                    var ctx = contextOrUserId as WingifyContext;
                    if (ctx == null || string.IsNullOrEmpty(ctx.Id))
                    {
                        LoggerService.Log(LogLevelEnum.ERROR, "Invalid context passed to setAlias API.");
                        throw new ArgumentException("TypeError: Invalid context");
                    }

                    if (ctx.Id == aliasId)
                    {
                        LoggerService.Log(LogLevelEnum.ERROR, "UserId and aliasId cannot be the same.");
                        return false;
                    }

                    userId = ctx.Id.Trim();
                }
                else
                {
                    LoggerService.Log(LogLevelEnum.ERROR, "Invalid context passed to setAlias API.");
                    throw new ArgumentException("TypeError: Invalid context");
                }

                // Block setAlias after input validation if panic mode is activated; send collect ping.
                if (panicControl.IsPanicModeActivated())
                {
                    BlockApiAndSendCollectPing(apiName, userId);
                    return false;
                }

                var result = AliasingUtil.SetAlias(userId, aliasId);
                return result != null;
            }
            catch (Exception error)
            {
                LoggerService.Log(LogLevelEnum.ERROR, "API_THROW_ERROR", new Dictionary<string, string>
                {
                    { "apiName", apiName },
                    { "err", error.ToString() }
                });
                return false;
            }
        }

        /// <summary>
        /// Stops SDK background activities (e.g. polling and batching).
        /// </summary>
        public void Shutdown()
        {
            try {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", ApiEnum.SHUTDOWN.GetValue() } });

                // stop polling thread
                this.vwoBuilder?.StopPolling();
                LoggerService.Log(LogLevelEnum.INFO, "POLLING_CLEARED", null);

                // if batching enabled, call the flushEvents method
                if (this.vwoBuilder.IsBatchingUsed)
                {
                    this.batchEventQueue.FlushAndClearTimer();
                    LoggerService.Log(LogLevelEnum.INFO, "BATCH_QUEUE_FLUSHED", null);
                }

                // ensure channel is fully drained and all network calls are completed
                NetworkUtil.DrainPostRequestQueueAsync().GetAwaiter().GetResult();
                LoggerService.Log(LogLevelEnum.INFO, "NETWORK_REQUEST_CHANNEL_DRAINED", null);
            } 
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", ApiEnum.SHUTDOWN.GetValue() }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.SHUTDOWN.GetValue() } });
            }
        }

        /// <summary>
        /// Flushes the events manually from the batch events queue.
        /// Blocked during disable mode (no collect ping is sent, unlike other APIs).
        /// </summary>
        /// <returns><c>true</c> if flush succeeded; <c>false</c> if blocked, batching disabled, or an error occurred.</returns>
        public bool FlushEvents()
        {
            string apiName = "FlushEvents";
            try
            {
                LoggerService.Log(LogLevelEnum.DEBUG, "API_CALLED", new Dictionary<string, string> { { "apiName", apiName } });

                if (panicControl.IsPanicModeActivated())
                {
                    // Flush is blocked during disable mode — no collect ping (unlike other APIs).
                    LoggerService.Log(LogLevelEnum.INFO, "API_BLOCKED_BY_PANIC_MODE",
                        new Dictionary<string, string> { { "apiName", apiName } });
                    return false;
                }
                
                if (this.batchEventQueue != null)
                {
                    this.batchEventQueue.FlushAndClearTimer();
                    return true;
                }
                else
                {
                    LogManager.GetInstance().ErrorLog("BATCHING_NOT_ENABLED", new Dictionary<string, string> { }, new Dictionary<string, object> { { "an", ApiEnum.FLUSH_EVENTS.GetValue() } });
                    return false;
                }
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("API_THROW_ERROR", new Dictionary<string, string> { { "apiName", apiName }, { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.FLUSH_EVENTS.GetValue() } });
                return false;
            }
        }

        /// <summary>
        /// Generates a UUID from the context.id
        /// </summary>
        /// <param name="context">The context to generate the UUID from</param>
        /// <param name="apiName">The name of the API calling this method</param>
        /// <returns>The UUID generated from the context.id</returns>
        private string GetUUIDFromContext(WingifyContext context, string apiName)
        {   
            // check if web connectivity is enabled in settings
            if (this.processedSettings.IsWebConnectivityEnabled != false)
            {
                // if web connectivity is enabled, check if context.id is a valid web UUID by checking its format
                if (UUIDUtils.IsWebUuid(context.Id))
                {
                    // if context.id is a valid web UUID, set it as uuid
                    LoggerService.Log(LogLevelEnum.DEBUG, "WEB_UUID_FOUND", new Dictionary<string, string> { { "apiName", apiName }, { "uuid", context.Id } });
                    return context.Id;
                }
                // if context.id is not a valid web UUID
                else
                {
                    // if context?.useIdForWeb is true and context.id is not a valid web UUID, throw error
                    if (context.UseIdForWeb == true)
                    {
                        throw new ArgumentException("UUID passed in context.id is not a valid UUID");
                    }
                    // if context?.useIdForWeb is false, fallback to server-side UUID derivation
                    string accountIdStr = this.processedSettings.AccountId.ToString();
                    string sdkKey = SettingsManager.GetInstance().SdkKey;
                    string defaultId = context.Id ?? $"{accountIdStr}_{sdkKey}";
                    return UUIDUtils.GetUUID(defaultId, accountIdStr);
                }
            }
            else
            {
                // if web connectivity is disabled, fallback to server-side UUID derivation
                string accountIdStr = this.processedSettings.AccountId.ToString();
                string sdkKey = SettingsManager.GetInstance().SdkKey;
                string defaultId = context.Id ?? $"{accountIdStr}_{sdkKey}";
                return UUIDUtils.GetUUID(defaultId, accountIdStr);
            }
        }
    }

    public class ObjectMapper
    {
        public Dictionary<string, object> ConvertValue<T>(T value)
        {
            return JsonConvert.DeserializeObject<Dictionary<string, object>>(JsonConvert.SerializeObject(value));
        }
    }
}
