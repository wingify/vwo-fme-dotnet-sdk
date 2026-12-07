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

namespace WingifyFmeSdk.Constants
{
    public static class Constants
    {
        public const string PLATFORM = "server";

        public const int MAX_TRAFFIC_PERCENT = 100;
        public const int MAX_TRAFFIC_VALUE = 10000;
        public const string STATUS_RUNNING = "RUNNING";

        public const int SEED_VALUE = 1;
        public const int MAX_EVENTS_PER_REQUEST = 5000;
        public const int DEFAULT_REQUEST_TIME_INTERVAL = 3; // 3 seconds
        public const int DEFAULT_EVENTS_PER_REQUEST = 100;
        public static string SDK_NAME => WingifyFmeSdk.Utils.BrandContext.IsViaVwo() ? "vwo-fme-dotnet-sdk" : "wingify-fme-dotnet-sdk";
        public const int SETTINGS_EXPIRY = 10000000; // Changed from long to int
        public const int SETTINGS_TIMEOUT = 50000; // Changed from long to int

        public static string HOST_NAME => WingifyFmeSdk.Utils.BrandContext.IsViaVwo() ? "dev.visualwebsiteoptimizer.com" : "edge.wingify.net";
        public static string EVENTS_HOST_NAME => WingifyFmeSdk.Utils.BrandContext.IsViaVwo() ? "dev.visualwebsiteoptimizer.com" : "collect.wingify.net";
        public const string SETTINGS_ENDPOINT = "/server-side/v2-settings";
        public const string WEBHOOK_SETTINGS_ENDPOINT = "/server-side/v2-pull";

        public const string VWO_FS_ENVIRONMENT = "vwo_fs_environment";
        public const string HTTPS_PROTOCOL = "https";

        public const int RANDOM_ALGO = 1;
        
        public const string VWO_META_MEG_KEY = "_vwo_meta_meg_";
        public const string FME = "fme";

        // Network retry constants
        public const int MAX_RETRIES = 3;
        public const int DEFAULT_MAX_REQUEST_QUEUE_CAPACITY = 25000;
        public const int DEFAULT_CONCURRENT_THREADS = 2;
        public const int MIN_CONCURRENT_THREADS = 1;

        // Retry configuration keys
        public const string RETRY_SHOULD_RETRY = "shouldRetry";
        public const string RETRY_MAX_RETRIES = "maxRetries";
        public const string RETRY_INITIAL_DELAY = "initialDelay";
        public const string RETRY_BACKOFF_MULTIPLIER = "backoffMultiplier";

        // Retry configuration defaults
        public static readonly Dictionary<string, object> DEFAULT_RETRY_CONFIG = new Dictionary<string, object>()
        {
            { RETRY_SHOULD_RETRY, true },
            { RETRY_MAX_RETRIES, 3 },
            { RETRY_INITIAL_DELAY, 2 },
            { RETRY_BACKOFF_MULTIPLIER, 2 }
        };

        // Debugger constants
        public const string FLAG_DECISION_GIVEN = "FLAG_DECISION_GIVEN";
        public const string V2_SETTINGS = "v2-settings";
        public const string POLLING = "polling";
        public const string BROWSER_STORAGE = "browserStorage";
        public const string NETWORK_CALL_FAILURE_AFTER_MAX_RETRIES = "NETWORK_CALL_FAILURE_AFTER_MAX_RETRIES";
        public const string NETWORK_CALL_SUCCESS_WITH_RETRIES = "NETWORK_CALL_SUCCESS_WITH_RETRIES";
        public const string IMPACT_ANALYSIS = "IMPACT_ANALYSIS";

        // Aliasing constants
        public const string KEY_USER_ID = "userId";
        public const string KEY_ALIAS_ID = "aliasId";

        // HTTP status code constants
        public const int HTTP_OK = 200;
        public const int HTTP_BAD_REQUEST = 400;
        public const int HTTP_SUCCESS_MIN = 200;
        public const int HTTP_SUCCESS_MAX = 299;
        public const int HTTP_SUCCESS_UPPER_BOUND = 300;

        public const int VARIATION_IS_PART_OF_HOLDOUT = 1;
        public const int VARIATION_NOT_PART_OF_HOLDOUT = 2;
        public const string NOT_IN_HOLDOUT_KEY_PREFIX = "_vwo_not_in_holdout_";

        // Internal events sampling constants (.NET uses server runtime only)
        public const string INTERNAL_EVENTS_SAMPLING_KEY = "sampling";
        public const string INTERNAL_EVENTS_ALWAYS_APPLY_SAMPLING_KEY = "alwaysApplySampling";
        public const string INTERNAL_EVENTS_USAGE_SAMPLING_KEY = "usage";
        public const string INTERNAL_EVENTS_DEBUG_SAMPLING_KEY = "debug";
        public const int INTERNAL_EVENTS_DEFAULT_SERVER_SAMPLING_PERCENT = 10;
        public const bool INTERNAL_EVENTS_DEFAULT_ALWAYS_APPLY_SAMPLING = false;

        public const string KEY_FORCED_USER_CHECK = "preSegmentationResult";
    }
}
