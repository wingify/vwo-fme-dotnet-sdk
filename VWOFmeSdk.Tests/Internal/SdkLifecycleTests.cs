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

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using VWOFlagTesting.Utils;
using VWOFmeSdk;
using VWOFmeSdk.Models.User;
using WingifyFmeSdk;
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Interfaces.Batching;
using WingifyFmeSdk.Interfaces.Networking;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Packages.NetworkLayer.Models;
using WingifyFmeSdk.Services;
using Xunit;

namespace VWOFlagTesting.Tests
{
    public class SdkLifecycleTests
    {
        public SdkLifecycleTests()
        {
            if (LoggerService.InfoMessages is null)
            {
                new LoggerService(new Dictionary<string, object> { { "level", "ERROR" } });
            }
        }

        private static WingifyInitOptions CreateInitOptions(
            string settingsJson,
            Action<WingifyFmeSdk.Models.SdkStatus> onStatus)
        {
            var options = new WingifyInitOptions
            {
                SdkKey = "test-sdk-key",
                AccountId = 123456,
                Settings = settingsJson,
                Logger = new Dictionary<string, object> { { "level", "ERROR" } },
                IsBatchingDisabled = true,
                OnStatus = onStatus,
            };
            return options;
        }

        private static string LoadBasicSettingsJson()
        {
            string filePath = Path.Combine(Directory.GetCurrentDirectory(), "Resources", "BASIC_ROLLOUT_SETTINGS.json");
            return File.ReadAllText(filePath);
        }

        private static string LoadPanicSettingsJson()
        {
            string settingsWithPanic = LoadBasicSettingsJson().TrimEnd();
            return settingsWithPanic.Substring(0, settingsWithPanic.Length - 1)
                + ",\"sdkMetaInfo\":{\"panic\":\"1000\"}}";
        }

        [Fact]
        public void Init_WithValidSettings_EmitsInitializingThenInitialized()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INITIALIZED,
                },
                receivedStatuses);
            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);
            client.Shutdown();
        }

        [Fact]
        public void Init_WithMissingSdkKey_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = new WingifyInitOptions
            {
                AccountId = 123456,
                OnStatus = status => receivedStatuses.Add(status.Status),
            };

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void Init_WithInvalidSettingsJson_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions("{ this is not valid json", status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void Init_WithEmptySettingsObject_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions("{}", status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_INITIALIZED, receivedStatuses);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void Init_WhenSettingsInvalid_StopsPollingAndDoesNotStartBatching()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions("{ this is not valid json", status =>
                receivedStatuses.Add(status.Status));
            options.PollInterval = 1000;
            options.IsBatchingDisabled = false;
            var builder = new WingifyBuilder(options);
            options.VwoBuilder = builder;

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.True(builder.stopPolling);
            Assert.False(builder.IsBatchingUsed);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void Shutdown_OnInitializedClient_EmitsShuttingDownThenShutdown()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);

            SdkStatusCodeEnum? statusDuringShuttingDown = null;
            options.OnStatus = status =>
            {
                receivedStatuses.Add(status.Status);
                if (status.Status == SdkStatusCodeEnum.SDK_SHUTTING_DOWN)
                {
                    statusDuringShuttingDown = client.GetStatus().Status;
                }
            };

            client.Shutdown();

            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INITIALIZED,
                    SdkStatusCodeEnum.SDK_SHUTTING_DOWN,
                    SdkStatusCodeEnum.SDK_SHUTDOWN,
                },
                receivedStatuses);
            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTTING_DOWN, statusDuringShuttingDown);
            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, client.GetStatus().Status);
        }

        [Fact]
        public void Shutdown_WhenAlreadyShutDown_IsIdempotentAndNotifiesShutdown()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));
            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);

            client.Shutdown();
            client.Shutdown();

            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, receivedStatuses[receivedStatuses.Count - 1]);
            Assert.Equal(2, receivedStatuses.FindAll(status => status == SdkStatusCodeEnum.SDK_SHUTDOWN).Count);
        }

        [Fact]
        public void OnStatus_ThrowingCallback_DoesNotBreakInitOrShutdown()
        {
            var options = CreateInitOptions(LoadBasicSettingsJson(), _ => throw new InvalidOperationException("boom"));
            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);

            client.Shutdown();
            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, client.GetStatus().Status);
        }

        [Fact]
        public void PanicLatch_OnSettingsApply_KeepsTurnedOffAtEndOfInit()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadPanicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_TURNED_OFF,
                },
                receivedStatuses);
            Assert.Equal(SdkStatusCodeEnum.SDK_TURNED_OFF, client.GetStatus().Status);
            client.Shutdown();
        }

        [Fact]
        public void ReentrantShutdown_FromOnStatusCallback_DoesNotThrow()
        {
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
            {
                if (status.Status == SdkStatusCodeEnum.SDK_SHUTTING_DOWN)
                {
                    Wingify.GetInstance()?.Shutdown();
                }
            });
            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);

            client.Shutdown();

            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, client.GetStatus().Status);
        }

        [Fact]
        public void Init_WithMissingAccountId_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = new WingifyInitOptions
            {
                SdkKey = "test-sdk-key",
                OnStatus = status => receivedStatuses.Add(status.Status),
            };

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void Init_WithAliasingEnabledAndNoGateway_ReturnsNullAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));
            options.IsAliasingEnabled = true;
            options.GatewayService = null;

            WingifyClient client = Wingify.Init(options);

            Assert.Null(client);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
        }

        [Fact]
        public void Init_WhenSettingsFetchReturns400_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = new WingifyInitOptions
            {
                SdkKey = "wrong-sdk-key",
                AccountId = 123456,
                Logger = new Dictionary<string, object> { { "level", "ERROR" } },
                IsBatchingDisabled = true,
                NetworkClientInterface = new StubNetworkClient(400, null),
                OnStatus = status => receivedStatuses.Add(status.Status),
            };

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_INITIALIZED, receivedStatuses);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_SHUTTING_DOWN, receivedStatuses);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_SHUTDOWN, receivedStatuses);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void VwoInit_WithValidSettings_EmitsInitializingThenInitialized()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = new VWOInitOptions
            {
                SdkKey = "test-sdk-key",
                AccountId = 123456,
                Settings = LoadBasicSettingsJson(),
                Logger = new Dictionary<string, object> { { "level", "ERROR" } },
                IsBatchingDisabled = true,
                OnStatus = status => receivedStatuses.Add(status.Status),
            };

            VWOClient client = VWO.Init(options);

            Assert.NotNull(client);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INITIALIZED,
                },
                receivedStatuses);
            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);
            client.Shutdown();
        }

        [Fact]
        public void VwoInit_WithMissingSdkKey_ReturnsClientAndEmitsInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = new VWOInitOptions
            {
                AccountId = 123456,
                OnStatus = status => receivedStatuses.Add(status.Status),
            };

            VWOClient client = VWO.Init(options);

            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INIT_FAILED, client.GetStatus().Status);
            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INIT_FAILED,
                },
                receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void InitThenShutdown_EmitsFullLifecycleSequence()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);
            client.Shutdown();

            Assert.Equal(
                new[]
                {
                    SdkStatusCodeEnum.SDK_INITIALIZING,
                    SdkStatusCodeEnum.SDK_INITIALIZED,
                    SdkStatusCodeEnum.SDK_SHUTTING_DOWN,
                    SdkStatusCodeEnum.SDK_SHUTDOWN,
                },
                receivedStatuses);
            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, client.GetStatus().Status);
        }

        [Fact]
        public void GetStatus_OnSuccessfulInit_ReportsInitialized()
        {
            var options = CreateInitOptions(LoadBasicSettingsJson(), null);

            WingifyClient client = Wingify.Init(options);

            Assert.NotNull(client);
            WingifyFmeSdk.Models.SdkStatus status = client.GetStatus();
            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, status.Status);
            client.Shutdown();
        }

        [Fact]
        public void PanicLatch_WhenActivatedAndCleared_ReportsTurnedOffThenInitialized()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));

            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);

            var panicSettings = Newtonsoft.Json.JsonConvert.DeserializeObject<Dictionary<string, object>>(LoadPanicSettingsJson());
            panicSettings["lastUpdatedOn"] = "2000000001";
            client.GetPanicModeForcedRefreshControlService()
                .ApplySettingsControl(panicSettings, SettingsControlApplyMode.APPLY);

            Assert.Equal(SdkStatusCodeEnum.SDK_TURNED_OFF, client.GetStatus().Status);
            Assert.Contains(SdkStatusCodeEnum.SDK_TURNED_OFF, receivedStatuses);

            client.GetPanicModeForcedRefreshControlService().ApplyCollectControlPayload(null);

            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);
            Assert.Contains(SdkStatusCodeEnum.SDK_INITIALIZED, receivedStatuses);
            client.Shutdown();
        }

        [Fact]
        public void ConcurrentShutdown_WaitsForRunningShutdown()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));
            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);

            var first = new Thread(() => client.Shutdown());
            var second = new Thread(() => client.Shutdown());
            first.Start();
            second.Start();
            first.Join();
            second.Join();

            Assert.Equal(SdkStatusCodeEnum.SDK_SHUTDOWN, client.GetStatus().Status);
            Assert.Contains(SdkStatusCodeEnum.SDK_SHUTTING_DOWN, receivedStatuses);
            Assert.Contains(SdkStatusCodeEnum.SDK_SHUTDOWN, receivedStatuses);
        }

        [Fact]
        public void PollingSettingsFetchFailure_DoesNotChangeStatusOrEmitInitFailed()
        {
            var receivedStatuses = new List<SdkStatusCodeEnum>();
            var options = CreateInitOptions(LoadBasicSettingsJson(), status =>
                receivedStatuses.Add(status.Status));
            options.PollInterval = 1000;
            options.NetworkClientInterface = new StubNetworkClient(400, null);

            WingifyClient client = Wingify.Init(options);
            Assert.NotNull(client);
            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);

            Thread.Sleep(1200);

            Assert.Equal(SdkStatusCodeEnum.SDK_INITIALIZED, client.GetStatus().Status);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_INIT_FAILED, receivedStatuses);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_SHUTTING_DOWN, receivedStatuses);
            Assert.DoesNotContain(SdkStatusCodeEnum.SDK_SHUTDOWN, receivedStatuses);

            client.Shutdown();
        }

        private sealed class StubNetworkClient : NetworkClientInterface
        {
            private readonly int _statusCode;
            private readonly string _responseData;

            public StubNetworkClient(int statusCode, string responseData)
            {
                _statusCode = statusCode;
                _responseData = responseData;
            }

            public ResponseModel GET(RequestModel request)
            {
                var response = new ResponseModel();
                response.SetStatusCode(_statusCode);
                response.SetData(_responseData);
                return response;
            }

            public ResponseModel POST(RequestModel request, IFlushInterface flushCallback)
            {
                var response = new ResponseModel();
                response.SetStatusCode(200);
                response.SetData("{}");
                return response;
            }
        }
    }
}
