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

using System.Collections.Generic;
using WingifyFmeSdk.Constants;
using WingifyFmeSdk.Services;
using Xunit;

namespace VWOFlagTesting.Tests
{
    public class PanicModeForcedRefreshControlServiceTests
    {
        private readonly PanicModeForcedRefreshControlService service = new PanicModeForcedRefreshControlService();

        public PanicModeForcedRefreshControlServiceTests()
        {
            // BatchEventQueue logs through LoggerService; load templates once for queue-discard scenarios.
            if (LoggerService.InfoMessages == null)
                new LoggerService(new Dictionary<string, object> { { "level", "ERROR" } });
        }

        private static Dictionary<string, object> FreshSettingsSnapshot(
            object lastUpdatedOn,
            Dictionary<string, object> overrides = null)
        {
            var snapshot = new Dictionary<string, object> { { "lastUpdatedOn", lastUpdatedOn } };
            if (overrides == null) return snapshot;
            foreach (var pair in overrides)
                snapshot[pair.Key] = pair.Value;
            return snapshot;
        }

        /// <summary>Builds a mock DaCDN collect/batch body with optional panicMode / forceRefresh.</summary>
        /// <param name="panicMode">panicMode token, or null to omit.</param>
        /// <param name="forceRefresh">forceRefresh token, or null to omit.</param>
        /// <returns>Mock response dictionary.</returns>
        private static Dictionary<string, object> Dacdn(object panicMode = null, object forceRefresh = null)
        {
            var body = new Dictionary<string, object>();
            if (panicMode != null)
                body[SdkControlWireKeys.PANIC_MODE_TIMESTAMP] = panicMode;
            if (forceRefresh != null)
                body[SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP] = forceRefresh;
            return body;
        }

        [Fact]
        public void ApplySettingsControl_IgnoresDuplicateSnapshotIds()
        {
            var payload = FreshSettingsSnapshot("1777026135", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 10 } } }
            });

            var first = service.ApplySettingsControl(payload);
            Assert.True(first.IsNewSettingsSnapshot);
            Assert.True(service.IsPanicModeActivated());

            var second = service.ApplySettingsControl(payload);
            Assert.False(second.IsNewSettingsSnapshot);
            Assert.False(second.ShouldTriggerForceRefresh);
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplySettingsControl_DefersPanicClearWhenPanicMissingWhileOn()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1776169618 } } }
            }));
            Assert.True(service.IsPanicModeActivated());

            var next = service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            Assert.True(next.NeedsCollectPingConfirmation);
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplySettingsControl_StaysOffWhenPanicMissingAndAlreadyOff()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            Assert.False(service.IsPanicModeActivated());

            service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplySettingsControl_IgnoresRootLevelDaCdnKeys()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1 } } }
            }));
            Assert.True(service.IsPanicModeActivated());

            var next = service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 999 },
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 888 }
            }));
            Assert.True(next.NeedsCollectPingConfirmation);
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplySettingsControl_ForceRefreshOnInitWhenRefreshPresent_Tts3149()
        {
            var result = service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1776162641 } } }
            }));
            Assert.True(result.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_DoesNotForceRefreshWhenRefreshOmitted()
        {
            var result = service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            Assert.False(result.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_TriggersForceRefreshWhenRefreshTokenIsNewer()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1776162641 } } }
            }));

            var next = service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1776169999 } } }
            }));
            Assert.True(next.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_IgnoresStaleSettingsPanicAfterDaCdnClear()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 2000 } } }
            }));
            service.ApplyCollectControlPayload(new Dictionary<string, object>());
            Assert.False(service.IsPanicModeActivated());

            var next = service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1000 } } }
            }));
            Assert.False(service.IsPanicModeActivated());
            Assert.False(next.NeedsCollectPingConfirmation);
        }

        [Fact]
        public void ApplySettingsControl_DoesNotTriggerForceRefreshForOlderRefreshToken_Tts3134()
        {
            var first = service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1776169999 } } }
            }));
            Assert.True(first.ShouldTriggerForceRefresh);

            var next = service.ApplySettingsControl(FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1776162641 } } }
            }));
            Assert.False(next.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_PollingDoesNotLatchPanic_RequestsPing()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1776169618 } } }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.False(service.IsPanicModeActivated());
            Assert.True(polled.NeedsCollectPingConfirmation);
            Assert.False(polled.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_PollingIgnoresRefreshToken()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1000 } } }
            }));

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 2000 } } }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.False(polled.ShouldTriggerForceRefresh);
            Assert.False(polled.NeedsCollectPingConfirmation);
        }

        [Fact]
        public void ApplySettingsControl_PollingRequestsPingWhenOffWhileOn()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1 }, { "refresh", 1 } } }
            }));
            Assert.True(service.IsPanicModeActivated());

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object>() }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.True(service.IsPanicModeActivated());
            Assert.True(polled.NeedsCollectPingConfirmation);
            Assert.False(polled.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_PollingRejectsStalePanicWithoutPing()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 2000 }, { "refresh", 2000 } } }
            }));

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1000 }, { "refresh", 2000 } } }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.True(service.IsPanicModeActivated());
            Assert.False(polled.NeedsCollectPingConfirmation);
            Assert.False(polled.ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplySettingsControl_PollingStaleRefreshDoesNotPingOrExtraFetch()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 2000 } } }
            }));

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 1000 } } }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.False(polled.ShouldTriggerForceRefresh);
            Assert.False(polled.NeedsCollectPingConfirmation);
        }

        [Fact]
        public void ApplySettingsControl_PollingOmitsRefreshDoesNotPing()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "refresh", 2000 } } }
            }));

            var polled = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object>() }
                }),
                SettingsControlApplyMode.POLLING);

            Assert.False(polled.ShouldTriggerForceRefresh);
            Assert.False(polled.NeedsCollectPingConfirmation);
        }

        [Fact]
        public void ApplySettingsControl_PollingDuplicateLastUpdatedOnDoesNotPingAgain()
        {
            var snapshot = FreshSettingsSnapshot("2", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 9 } } }
            });
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            service.ApplySettingsControl(snapshot, SettingsControlApplyMode.POLLING);

            var duplicate = service.ApplySettingsControl(snapshot, SettingsControlApplyMode.POLLING);
            Assert.False(duplicate.NeedsCollectPingConfirmation);
            Assert.False(duplicate.IsNewSettingsSnapshot);
        }

        [Fact]
        public void ApplySettingsControl_PostPingFetchDoesNotRelatchPanic()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1705924217 } } }
            }));
            Assert.True(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(new Dictionary<string, object>());
            Assert.False(service.IsPanicModeActivated());

            var fetched = service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1705929999 } } }
                }),
                SettingsControlApplyMode.POST_PING_FETCH);

            Assert.False(service.IsPanicModeActivated());
            Assert.False(fetched.ShouldTriggerForceRefresh);
            Assert.False(fetched.NeedsCollectPingConfirmation);
        }

        [Fact]
        public void ApplyCollectControlPayload_AppliesDaCdnPanicAndRefresh()
        {
            var result = service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { "timestamp", "1777026135" },
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 1776668404 },
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1776669404 }
            });

            Assert.True(result.IsPanicModeActivated);
            Assert.True(result.ShouldTriggerForceRefresh);
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplyCollectControlPayload_ClearsPanicOnBatchEchoWithoutControlKeys()
        {
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1 }
            });
            Assert.True(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(new Dictionary<string, object> { { "ev", new object[0] } });
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplyCollectControlPayload_ClearsPanicOnCollectEchoWithoutControlKeys()
        {
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 111 }
            });
            Assert.True(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { "d", new Dictionary<string, object> { { "msgId", "x" } } }
            });
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplyCollectControlPayload_ClearsPanicWhenPanicModeValueIsEmpty()
        {
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1 }
            });
            Assert.True(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, "" }
            });
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void ApplyCollectControlPayload_DoesNotRetriggerSameForceRefreshToken()
        {
            var body = new Dictionary<string, object>
            {
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 1776668404 },
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1776669404 }
            };

            Assert.True(service.ApplyCollectControlPayload(body).ShouldTriggerForceRefresh);
            Assert.False(service.ApplyCollectControlPayload(body).ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplyCollectControlPayload_IgnoresOlderForceRefreshToken_Tts3134()
        {
            Assert.True(service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 1776668404 }
            }).ShouldTriggerForceRefresh);

            Assert.False(service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 1776660001 }
            }).ShouldTriggerForceRefresh);
        }

        [Fact]
        public void ApplyCollectControlPayload_NullBodyClearsPanicButKeepsLastPanicToken()
        {
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 2000 }
            });
            Assert.True(service.IsPanicModeActivated());

            var cleared = service.ApplyCollectControlPayload(null);
            Assert.False(service.IsPanicModeActivated());
            Assert.True(cleared.ShouldTriggerForceRefresh);
            Assert.True(cleared.IsRefreshFromPanicClear);

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1000 }
            });
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void SetOnPanicActivated_FiresOnceOnOffToOn()
        {
            int calls = 0;
            service.SetOnPanicActivated(() => calls++);

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1000 }
            });
            Assert.Equal(1, calls);

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 2000 }
            });
            Assert.Equal(1, calls);
        }

        [Fact]
        public void SetOnPanicActivated_FiresAgainAfterClearAndReenable()
        {
            int calls = 0;
            service.SetOnPanicActivated(() => calls++);

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1000 }
            });
            service.ApplyCollectControlPayload(new Dictionary<string, object>());
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 2000 }
            });
            Assert.Equal(2, calls);
        }

        [Fact]
        public void SetOnPanicActivated_DoesNotFireForStaleDaCdnPanicWhileOff()
        {
            int calls = 0;
            service.SetOnPanicActivated(() => calls++);

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 2000 }
            });
            service.ApplyCollectControlPayload(new Dictionary<string, object>());
            calls = 0;

            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1000 }
            });
            Assert.False(service.IsPanicModeActivated());
            Assert.Equal(0, calls);
        }

        [Fact]
        public void SetOnPanicActivated_FiresWhenApplyLatchesFromSdkMeta()
        {
            int calls = 0;
            service.SetOnPanicActivated(() => calls++);

            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1705924217 } } }
            }));
            Assert.Equal(1, calls);
        }

        [Fact]
        public void TryStartRefresh_AllowsOnlyOneInFlightRefresh()
        {
            Assert.True(service.TryStartRefresh());
            Assert.False(service.TryStartRefresh());
            service.FinishRefresh();
            Assert.True(service.TryStartRefresh());
        }

        [Fact]
        public void FinishRefresh_DoesNotClaimEnabledWhenPanicStillOn()
        {
            service.ApplyCollectControlPayload(new Dictionary<string, object> { { "panicMode", 9 } });
            Assert.True(service.TryStartRefresh());
            service.FinishRefresh(true);
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void TryStartPanicClearConfirmation_AllowsOnlyOneInFlightPing()
        {
            Assert.True(service.TryStartPanicClearConfirmation());
            Assert.False(service.TryStartPanicClearConfirmation());
            service.FinishPanicClearConfirmation();
            Assert.True(service.TryStartPanicClearConfirmation());
        }

        [Fact]
        public void IsolatedInstances_DoNotShareLatch()
        {
            var other = new PanicModeForcedRefreshControlService();
            service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { SdkControlWireKeys.PANIC_MODE_TIMESTAMP, 1000 }
            });

            Assert.True(service.IsPanicModeActivated());
            Assert.False(other.IsPanicModeActivated());
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_RejectsOlderAndDuplicate_Tts3135()
        {
            Assert.True(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1000")));

            service.ApplySettingsControl(FreshSettingsSnapshot("2000"));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1500")));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("2000")));
            Assert.True(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("3000")));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_UsesVersionWhenLastUpdatedOnMissing()
        {
            service.ApplySettingsControl(new Dictionary<string, object> { { "version", "1705924217" } });

            Assert.False(service.ShouldApplySettingsSnapshot(new Dictionary<string, object> { { "version", "1705924000" } }));
            Assert.True(service.ShouldApplySettingsSnapshot(new Dictionary<string, object> { { "version", "1705925000" } }));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_RejectsMissingTimestampAfterRealSnapshot()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1000"));
            Assert.False(service.ShouldApplySettingsSnapshot(new Dictionary<string, object>()));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_RejectsEmptyLastUpdatedOnEvenWhenVersionIsNewer()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1000"));
            Assert.False(service.ShouldApplySettingsSnapshot(new Dictionary<string, object>
            {
                { "lastUpdatedOn", "" },
                { "version", "9999" }
            }));
        }

        [Fact]
        public void ApplySettingsControl_DoesNotApplyControlWhenLastUpdatedOnIsEmpty()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1"));
            Assert.False(service.IsPanicModeActivated());

            var next = service.ApplySettingsControl(new Dictionary<string, object>
            {
                { "lastUpdatedOn", "" },
                { "version", "2" },
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 99 } } }
            });
            Assert.False(next.IsNewSettingsSnapshot);
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_RejectsEmptyStringTimestamp()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1000"));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("")));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_ComparesNumericTokens()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot(1705924217));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot(1705924000)));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot(1705924217)));
            Assert.True(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot(1705925000)));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_ComparesStringTokens()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1705924217"));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1705924000")));
            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1705924217")));
            Assert.True(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1705925000")));
        }

        [Fact]
        public void ShouldApplySettingsSnapshot_RejectsStaleEvenWithCampaigns()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("2000", new Dictionary<string, object>
            {
                { "campaigns", new object[] { new Dictionary<string, object> { { "id", "campaign-new" } } } }
            }));

            Assert.False(service.ShouldApplySettingsSnapshot(FreshSettingsSnapshot("1500", new Dictionary<string, object>
            {
                { "campaigns", new object[] { new Dictionary<string, object> { { "id", "campaign-old" } } } }
            })));
        }

        [Fact]
        public void Scenario_PanicTurnsOnOnlyAfterCollectorPingConfirmation()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object>() }
            }));
            service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 2000 } } }
                }),
                SettingsControlApplyMode.POLLING);
            Assert.False(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(Dacdn(panicMode: 2000));
            Assert.True(service.IsPanicModeActivated());
        }

        [Fact]
        public void Scenario_PanicTurnsOffOnlyAfterCollectorPingConfirmation()
        {
            service.ApplySettingsControl(FreshSettingsSnapshot("1", new Dictionary<string, object>
            {
                { "sdkMetaInfo", new Dictionary<string, object> { { "panic", 1 } } }
            }));
            service.ApplySettingsControl(
                FreshSettingsSnapshot("2", new Dictionary<string, object>
                {
                    { "sdkMetaInfo", new Dictionary<string, object>() }
                }),
                SettingsControlApplyMode.POLLING);
            Assert.True(service.IsPanicModeActivated());

            service.ApplyCollectControlPayload(new Dictionary<string, object> { { "ev", new object[0] } });
            Assert.False(service.IsPanicModeActivated());
        }

        [Fact]
        public void Scenario_DacdnForceRefreshOnBatchBodyWithControlKeys()
        {
            var result = service.ApplyCollectControlPayload(new Dictionary<string, object>
            {
                { "ev", new object[0] },
                { SdkControlWireKeys.FORCE_REFRESH_TIMESTAMP, 1776668404 }
            });
            Assert.True(result.ShouldTriggerForceRefresh);
        }

        /// <summary>Builds a nested batch-event payload used by queue-discard tests.</summary>
        /// <returns>A sample event dictionary.</returns>
        private static Dictionary<string, object> SampleBatchEvent()
        {
            return new Dictionary<string, object>
            {
                {
                    "d", new Dictionary<string, object>
                    {
                        {
                            "event", new Dictionary<string, object>
                            {
                                { "props", new Dictionary<string, object> { { "name", "e1" } } }
                            }
                        }
                    }
                }
            };
        }

        [Fact]
        public void Flush_DuringPanicDiscardsQueuedEventsWithoutSending()
        {
            var queue = new BatchEventQueue(1000, 3600, 1, "sdk-key", null, service);
            for (int i = 0; i < 5; i++)
                queue.Enqueue(SampleBatchEvent());

            try
            {
                service.ApplyCollectControlPayload(Dacdn(panicMode: 1000));
                Assert.True(service.IsPanicModeActivated());
                queue.Flush(true);
                Assert.Equal(0, queue.DiscardQueuedEvents());
            }
            finally
            {
                queue.FlushAndClearTimer();
            }
        }

        [Fact]
        public void Scenario_HundredQueuedEventsDiscardedWhenPanicTurnsOn()
        {
            var queue = new BatchEventQueue(1000, 3600, 1, "sdk-key", null, service);
            int discarded = 0;
            service.SetOnPanicActivated(() => { discarded = queue.DiscardQueuedEvents(); });

            var sample = SampleBatchEvent();
            for (int i = 0; i < 100; i++)
                queue.Enqueue(sample);

            try
            {
                service.ApplyCollectControlPayload(Dacdn(panicMode: 1000));
                Assert.Equal(100, discarded);
                Assert.Equal(0, queue.DiscardQueuedEvents());
                Assert.True(service.IsPanicModeActivated());
            }
            finally
            {
                queue.FlushAndClearTimer();
            }
        }
    }
}
