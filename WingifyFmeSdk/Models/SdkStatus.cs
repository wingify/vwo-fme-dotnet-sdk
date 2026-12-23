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
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Models.User;

namespace WingifyFmeSdk.Models
{
    /// <summary>
    /// Snapshot of the SDK lifecycle status. <see cref="GetStatus"/> returns this name.
    /// </summary>
    public class SdkStatus
    {
        /// <summary>
        /// Current lifecycle status, for example <see cref="SdkStatusCodeEnum.SDK_INITIALIZED"/>.
        /// </summary>
        public SdkStatusCodeEnum Status { get; }

        /// <summary>
        /// Creates a status snapshot.
        /// </summary>
        /// <param name="status">Lifecycle status.</param>
        public SdkStatus(SdkStatusCodeEnum status)
        {
            Status = status;
        }

        /// <inheritdoc />
        public override string ToString()
        {
            return Status.ToString();
        }
    }

    /// <summary>
    /// Invokes consumer <see cref="WingifyInitOptions.OnStatus"/> callbacks without letting handler exceptions break init or shutdown.
    /// </summary>
    internal static class SdkStatusNotifier
    {
        /// <summary>
        /// Delivers a status update to the consumer callback when one is registered.
        /// </summary>
        /// <param name="onStatus">Callback from init options.</param>
        /// <param name="sdkStatusCode">Status to report.</param>
        public static void Notify(Action<SdkStatus> onStatus, SdkStatusCodeEnum sdkStatusCode)
        {
            if (onStatus is null)
            {
                return;
            }

            try
            {
                onStatus(new SdkStatus(sdkStatusCode));
            }
            catch
            {
                // Consumer callback errors must not break SDK init or shutdown.
            }
        }
    }

    /// <summary>
    /// Shared init-status notifications for <see cref="Wingify"/> and <see cref="VWOFmeSdk.VWO"/> entry points.
    /// </summary>
    internal static class SdkLifecycleCoordinator
    {
        /// <summary>
        /// Reports that SDK initialization has started.
        /// </summary>
        /// <param name="options">Init options that may carry <see cref="WingifyInitOptions.OnStatus"/>.</param>
        public static void NotifyInitializing(WingifyInitOptions options)
        {
            SdkStatusNotifier.Notify(options?.OnStatus, SdkStatusCodeEnum.SDK_INITIALIZING);
        }

        /// <summary>
        /// Reports that SDK initialization failed before or during client setup.
        /// </summary>
        /// <param name="options">Init options that may carry <see cref="WingifyInitOptions.OnStatus"/>.</param>
        public static void NotifyInitFailed(WingifyInitOptions options)
        {
            SdkStatusNotifier.Notify(options?.OnStatus, SdkStatusCodeEnum.SDK_INIT_FAILED);
        }

        /// <summary>
        /// Stops background work from a failed first init, then notifies <see cref="SdkStatusCodeEnum.SDK_INIT_FAILED"/>.
        /// Does not emit shutdown statuses. Settings fetch failures during polling must not call this.
        /// The failed client is kept so callers can read <see cref="SdkStatusCodeEnum.SDK_INIT_FAILED"/> from <c>GetStatus()</c>.
        /// </summary>
        /// <param name="options">Init options that may carry <see cref="WingifyInitOptions.OnStatus"/>.</param>
        /// <param name="client">Client created during <c>SetInstance</c>, or <c>null</c> when setup did not run.</param>
        /// <returns>void</returns>
        public static void TerminateFailedInit(WingifyInitOptions options, WingifyClient client)
        {
            if (client != null)
            {
                client.StopBackgroundWorkAfterInitFailure();
            }

            NotifyInitFailed(options);
        }

        /// <summary>
        /// Reports the post-setup lifecycle status. Panic already notified <see cref="SdkStatusCodeEnum.SDK_TURNED_OFF"/>.
        /// </summary>
        /// <param name="options">Init options that may carry <see cref="WingifyInitOptions.OnStatus"/>.</param>
        /// <param name="client">Client used to read the resolved lifecycle status.</param>
        /// <returns>void</returns>
        public static void NotifyInitCompleted(WingifyInitOptions options, WingifyClient client)
        {
            if (client is null)
            {
                NotifyInitFailed(options);
                return;
            }

            SdkStatusCodeEnum status = client.GetStatus().Status;
            if (status == SdkStatusCodeEnum.SDK_INITIALIZED)
            {
                SdkStatusNotifier.Notify(options?.OnStatus, SdkStatusCodeEnum.SDK_INITIALIZED);
            }
            else if (status == SdkStatusCodeEnum.SDK_INIT_FAILED)
            {
                SdkStatusNotifier.Notify(options?.OnStatus, SdkStatusCodeEnum.SDK_INIT_FAILED);
            }
            // SDK_TURNED_OFF is reported when panic latches. Do not map it to SDK_INIT_FAILED.
        }

        /// <summary>
        /// Returns whether the client completed constructor setup successfully.
        /// Panic mode still counts as a completed setup; lifecycle is then <see cref="SdkStatusCodeEnum.SDK_TURNED_OFF"/>.
        /// </summary>
        /// <param name="client">Client returned from <c>SetInstance</c>.</param>
        /// <returns><c>true</c> when setup succeeded, including when panic is already on.</returns>
        public static bool IsClientInitialized(WingifyClient client)
        {
            if (client is null)
            {
                return false;
            }

            SdkStatusCodeEnum status = client.GetStatus().Status;
            return status == SdkStatusCodeEnum.SDK_INITIALIZED
                || status == SdkStatusCodeEnum.SDK_TURNED_OFF;
        }
    }
}
