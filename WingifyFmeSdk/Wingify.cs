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

using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Utils;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Models;


namespace WingifyFmeSdk
{
    public class Wingify : WingifyClient
    {
        private static WingifyBuilder vwoBuilder;
        private static Wingify instance;

        /// <summary>
        /// Constructor for the Wingify class.
        /// Initializes a new instance of Wingify with the provided options.
        /// </summary>
        /// <param name="settings">Configuration settings for the Wingify instance.</param>
        /// <param name="options">Configuration options for the Wingify instance.</param>
        public Wingify(string settings, WingifyInitOptions options, WingifyBuilder vwoBuilder) : base(settings, options, vwoBuilder) { }

        /// <summary>
        /// Sets the singleton instance of VWO.
        /// Configures and builds the Wingify instance using the provided options.
        /// </summary>
        /// <param name="options">Configuration options for setting up VWO.</param>
        /// <returns>A configured Wingify instance.</returns>
        private static Wingify SetInstance(WingifyInitOptions options)
        {
            if (options.VwoBuilder != null)
            {
                vwoBuilder = options.VwoBuilder;
            }
            else
            {
                vwoBuilder = new WingifyBuilder(options);
            }

            vwoBuilder
                .SetMaxRequestQueueCapacity()
                .SetLogger()
                .SetSettingsManager()
                .SetStorage()
                .SetNetworkManager()
                .SetSegmentation()
                .InitPolling()
                .InitUsageStats();

            string settings = null;
            // Missing credentials cannot fetch settings. Keep a failed client instead of returning null.
            if (HasRequiredCredentials(options))
            {
                if (!string.IsNullOrEmpty(options.Settings))
                {
                    settings = options.Settings;
                    vwoBuilder.SetSettings(settings);
                } 
                else if (vwoBuilder.settingsSetManually)
                {
                    settings = vwoBuilder.GetOriginalSettings();
                }
                else
                {
                    settings = vwoBuilder.GetSettings(false);
                }
            }
            // Create the Wingify instance
            Wingify vwoInstance = new Wingify(settings, options, vwoBuilder);

            // Set WingifyClient instance in WingifyBuilder
            vwoBuilder.SetWingifyClient(vwoInstance);
            vwoBuilder.InitBatching();
            return vwoInstance;
        }

        /// <summary>
        /// Gets the singleton instance of VWO.
        /// </summary>
        /// <returns>The singleton instance of VWO.</returns>
        public static Wingify GetInstance()
        {
            return instance;
        }

        /// <summary>
        /// Starts the SDK and returns the client.
        /// If you pass <c>OnStatus</c>, it is called for init, panic, and shutdown updates.
        /// Missing <c>SdkKey</c> or <c>AccountId</c>, or settings that cannot be used, still returns the client with <see cref="SdkStatusCodeEnum.SDK_INIT_FAILED"/>.
        /// </summary>
        /// <param name="options">Init options, including credentials and the optional <c>OnStatus</c> callback.</param>
        /// <returns>The client. Returns <c>null</c> when <paramref name="options"/> is null, or when aliasing is on and the gateway URL is missing.</returns>
        public static Wingify Init(WingifyInitOptions options)
        {
            // Start timer for total init time
            var initStartTime = DateTime.UtcNow;

            // Tell the caller init has started, even if credentials are missing.
            SdkLifecycleCoordinator.NotifyInitializing(options);

            Wingify client = null;
            try
            {
                if (options is null)
                {
                    SdkLifecycleCoordinator.NotifyInitFailed(options);
                    return null;
                }

                // Log the missing credential, then keep going so we can still return a failed client.
                if (string.IsNullOrEmpty(options.SdkKey))
                {
                    string message = LogMessageUtil.BuildMessage("SDK key is required to initialize VWO. Please provide the sdkKey in the options.", null);
                    Console.Error.WriteLine(message);
                }
                else if (options.AccountId is null || string.IsNullOrEmpty(options.AccountId.ToString()))
                {
                    string message = LogMessageUtil.BuildMessage("Account ID is required to initialize VWO. Please provide the accountId in the options.", null);
                    Console.Error.WriteLine(message);
                }

                // Aliasing without a gateway still fails closed and returns null.
                if (HasRequiredCredentials(options) && options.IsAliasingEnabled && (options.GatewayService is null || string.IsNullOrEmpty(options.GatewayService["url"].ToString())))
                {
                    string message = LogMessageUtil.BuildMessage("Please provide the gatewayService URL in the options if aliasing is enabled", null);
                    Console.Error.WriteLine(message);
                    SdkLifecycleCoordinator.NotifyInitFailed(options);
                    return null;
                }

                client = SetInstance(options);
                instance = client;

                // Failed settings or missing credentials: stop background work, keep the client, and report SDK_INIT_FAILED.
                if (!SdkLifecycleCoordinator.IsClientInitialized(client))
                {
                    SdkLifecycleCoordinator.TerminateFailedInit(options, client);
                    return client;
                }

                // Stop timer for total init time
                var initEndTime = DateTime.UtcNow;
                var sdkInitTime = (int)(initEndTime - initStartTime).TotalMilliseconds;


                // wasInitialized is used to check if the SDK was initialized earlier
                bool wasInitialized = false;
                var originalSettingsString = vwoBuilder.GetOriginalSettings();
                if (!string.IsNullOrEmpty(originalSettingsString))
                {
                    // originalSettings is a string, so we need to parse it to a dictionary 
                    var originalSettings = JsonConvert.DeserializeObject<Dictionary<string, object>>(originalSettingsString);
                    // Check if sdkMetaInfo exists and contains wasInitializedEarlier
                    if (originalSettings.ContainsKey("sdkMetaInfo") && originalSettings["sdkMetaInfo"] != null)
                    {
                        var sdkMetaInfo = JsonConvert.DeserializeObject<Dictionary<string, object>>(originalSettings["sdkMetaInfo"].ToString());
                        // Check if wasInitializedEarlier exists in sdkMetaInfo
                        wasInitialized = sdkMetaInfo.ContainsKey("wasInitializedEarlier") ? (bool)sdkMetaInfo["wasInitializedEarlier"] : false;
                    }
                    else
                    {
                        wasInitialized = false;
                    }
                }
                else
                {
                    wasInitialized = false;
                }

                var settingsManager = vwoBuilder.GetSettingsManager();
                if (!wasInitialized && settingsManager != null && settingsManager.IsSettingsValid)
                {
                    // Skip SDK init telemetry when panic mode is on at first init.
                    if (client.IsPanicModeActivated())
                    {
                        LoggerService.Log(LogLevelEnum.INFO, "API_BLOCKED_BY_PANIC_MODE",
                            new Dictionary<string, string> { { "apiName", EventEnum.SDK_INIT_EVENT.GetValue() } });
                    }
                    else
                    {
                        EventUtil.SendSdkInitEvent();
                    }
                }

                var internalEventsThrottleService = InternalEventsThrottleService.Default;
                var settingsDocument = InternalEventsSamplingUtil.ParseSettingsDocument(originalSettingsString);

                long? usageStatsAccountId = InternalEventsSamplingUtil.GetUsageStatsAccountId(settingsDocument);
                if (usageStatsAccountId.HasValue
                    && internalEventsThrottleService.ShouldSendUsageStatsEvent(settingsDocument)
                    && !client.IsPanicModeActivated())
                {
                    int? settingsFetchTime = settingsManager != null ? settingsManager.SettingsFetchTime : (int?)null;
                    EventUtil.SendSDKUsageStatsEvent(
                        (int)usageStatsAccountId.Value,
                        settingsFetchTime,
                        sdkInitTime,
                        options);
                }

                // Panic already sent SDK_TURNED_OFF. Otherwise this sends SDK_INITIALIZED or SDK_INIT_FAILED.
                SdkLifecycleCoordinator.NotifyInitCompleted(options, client);
                return client;
            }
            catch (Exception)
            {
                // Setup already finished: keep the resolved lifecycle instead of remapping it to INIT_FAILED.
                if (client != null && SdkLifecycleCoordinator.IsClientInitialized(client))
                {
                    return client;
                }

                SdkLifecycleCoordinator.NotifyInitFailed(options);
                return client;
            }
        }

        /// <summary>
        /// Generates the visitor UUID the SDK uses for a user and account.
        /// The result matches the UUID stored for that user during flag evaluation and tracking.
        /// Does not require <see cref="Init"/>.
        /// </summary>
        /// <param name="userId">The unique identifier for the user.</param>
        /// <param name="accountId">The account ID.</param>
        /// <returns>A UUID string without dashes, in uppercase.</returns>
        public static string GetUUID(string userId, string accountId)
        {
            return UUIDUtils.GetUUID(userId, accountId);
        }

        /// <summary>
        /// Checks whether init has the credentials needed to fetch settings.
        /// </summary>
        /// <param name="options">Init options from the caller. Can be null.</param>
        /// <returns><c>true</c> when both <c>SdkKey</c> and <c>AccountId</c> are present.</returns>
        private static bool HasRequiredCredentials(WingifyInitOptions options)
        {
            return options != null
                && !string.IsNullOrEmpty(options.SdkKey)
                && options.AccountId != null
                && !string.IsNullOrEmpty(options.AccountId.ToString());
        }
    }
}
