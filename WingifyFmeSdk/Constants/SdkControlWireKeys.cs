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

namespace WingifyFmeSdk.Constants
{
    /// <summary>
    /// Wire-level JSON keys for panic / forced-settings-refresh timestamps.
    ///
    /// Settings: only <c>sdkMetaInfo.panic</c> and <c>sdkMetaInfo.refresh</c> are read.
    /// DaCDN collect/batch bodies use <c>panicMode</c> and <c>forceRefresh</c>.
    /// </summary>
    public static class SdkControlWireKeys
    {
        // settings.sdkMetaInfo.panic — disable mode ON timestamp from settings polling/webhook
        public const string SETTINGS_SDK_META_PANIC_TIMESTAMP = "panic";

        // settings.sdkMetaInfo.refresh — force-refresh token from settings polling/webhook
        public const string SETTINGS_SDK_META_REFRESH_TIMESTAMP = "refresh";

        // DaCDN collect/batch response — disable mode ON timestamp
        public const string PANIC_MODE_TIMESTAMP = "panicMode";

        // DaCDN collect/batch response — force-refresh token
        public const string FORCE_REFRESH_TIMESTAMP = "forceRefresh";
    }
}
