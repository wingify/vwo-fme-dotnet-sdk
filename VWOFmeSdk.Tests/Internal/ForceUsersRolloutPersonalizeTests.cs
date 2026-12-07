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
using Newtonsoft.Json.Linq;
using VWOFlagTesting.Utils;
using VWOFmeSdk;
using VWOFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Storage;
using Xunit;

namespace VWOFlagTesting.Tests
{
    /// <summary>
    /// Force users (<c>whitelistedSegments</c>) on Rollout / Personalize (Runs A–I).
    /// Mirrors Node ForceUsersRolloutPersonalize.test.ts.
    /// </summary>
    public class ForceUsersRolloutPersonalizeTests
    {
        private const string SdkKey = "abcd";
        // Must match fixture accountId so UUID hashes in whitelistedSegments align
        private const int AccountId = 123456;

        private const string ForcedUser = "qa_forced";
        private const string ForcedUser2 = "qa_forced_2";
        private const string ForcedOffUser = "qa_forced_off";
        private const string ControlUser = "other_user";

        // Precomputed UUID hashes for accountId 123456 (same values used in fixtures)
        private const string QaForcedHash = "2379B0C13B8F50D6ADCCD1CE321D4D67";
        private const string QaForced2Hash = "301D9C959DBA5E099192FA96A6B8D7F1";
        private const string QaForcedOffHash = "E89A55A422685BFCA432891E91352D7E";

        public ForceUsersRolloutPersonalizeTests()
        {
            // Clear storage so prior tests cannot short-circuit evaluation
            Storage.Instance.AttachConnector(null);
        }

        // -------------------------------------------------------------------------
        // Run A — Rollout Force On at 0% traffic
        // -------------------------------------------------------------------------

        /// <summary>
        /// Forced user should get the rollout even when traffic is 0%.
        /// </summary>
        [Fact]
        public void RolloutForcedUserGetsOnAtZeroPercentTraffic()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_USERS_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal(42L, AsLong(flag.GetVariable("int", 0)));
            Assert.Equal("forced_rollout", flag.GetVariable("string", ""));
        }

        /// <summary>
        /// Comma-separated force list should force the second hashed user too.
        /// </summary>
        [Fact]
        public void RolloutCommaStringSecondUserIsAlsoForced()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_USERS_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser2));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal("forced_rollout", flag.GetVariable("string", ""));
        }

        // -------------------------------------------------------------------------
        // Run B — Rollout + Personalize both forced
        // -------------------------------------------------------------------------

        /// <summary>
        /// When both are forced, rollout gates on and personalize variables win.
        /// </summary>
        [Fact]
        public void RolloutAndPersonalizeBothForcedReturnsPersonalizeVariables()
        {
            var vwo = InitializeVwoClient("ROLLOUT_AND_PERSONALIZE_FORCE_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal("personalize_forced", flag.GetVariable("string", ""));
        }

        /// <summary>
        /// Personalize-only force should enable the flag without an audience match.
        /// </summary>
        [Fact]
        public void PersonalizeOnlyFeatureForcedWithoutAudienceMatch()
        {
            var vwo = InitializeVwoClient("PERSONALIZE_FORCE_USERS_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal(77L, AsLong(flag.GetVariable("int", 0)));
            Assert.Equal("forced_personalize", flag.GetVariable("string", ""));
        }

        // -------------------------------------------------------------------------
        // Run C — Personalize force cannot bypass a failed rollout gate
        // -------------------------------------------------------------------------

        /// <summary>
        /// Personalize force alone must not enable the flag when rollout stays off.
        /// </summary>
        [Fact]
        public void PersonalizeForceAloneUnderZeroPercentRolloutLeavesFlagDisabled()
        {
            var vwo = InitializeVwoClient("ROLLOUT_0_PERSONALIZE_FORCE_ONLY_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Run D — Multi-rollout priority
        // -------------------------------------------------------------------------

        /// <summary>
        /// First rollout misses; second rollout Force On should win.
        /// </summary>
        [Fact]
        public void FirstRolloutMissesThenSecondForcedRolloutWins()
        {
            var vwo = InitializeVwoClient("MULTI_ROLLOUT_FORCE_SECOND_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal("second_rollout_forced", flag.GetVariable("string", ""));
        }

        // -------------------------------------------------------------------------
        // Run E — Force master switch off
        // -------------------------------------------------------------------------

        /// <summary>
        /// When isForcedVariationEnabled is false, whitelistedSegments must be ignored.
        /// </summary>
        [Fact]
        public void IsForcedVariationEnabledFalseIgnoresWhitelistedSegments()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_DISABLED_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Run F — Control / non-forced user
        // -------------------------------------------------------------------------

        /// <summary>
        /// Non-forced user should stay off at 0% rollout traffic.
        /// </summary>
        [Fact]
        public void ControlUserNotForcedOnRolloutAtZeroPercent()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_USERS_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ControlUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Non-forced user should not get personalize without matching audience.
        /// </summary>
        [Fact]
        public void ControlUserNotForcedOnPersonalizeWithoutAudience()
        {
            var vwo = InitializeVwoClient("PERSONALIZE_FORCE_USERS_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ControlUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Non-forced user should stay off when both force lists exist but they are not on them.
        /// </summary>
        [Fact]
        public void ControlUserNotForcedWhenRolloutAndPersonalizeListsExist()
        {
            var vwo = InitializeVwoClient("ROLLOUT_AND_PERSONALIZE_FORCE_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ControlUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Run G — Rollout Force Off hard exclude
        // -------------------------------------------------------------------------

        /// <summary>
        /// Force Off user must be hard-excluded even when traffic would otherwise pass.
        /// </summary>
        [Fact]
        public void RolloutForceOffUserExcludedEvenAtHundredPercentTraffic()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_OFF_HARD_EXCLUDE_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Sibling Force On user should still get the rollout while another user is Force Off.
        /// </summary>
        [Fact]
        public void RolloutForceOnUserStillGetsRolloutWhenSiblingIsForceOff()
        {
            var vwo = InitializeVwoClient("ROLLOUT_FORCE_OFF_HARD_EXCLUDE_SETTINGS.json");
            var flag = vwo.GetFlag("feature1", User(ForcedUser2));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal("forced_rollout", flag.GetVariable("string", ""));
        }

        /// <summary>
        /// Force-Off-only list must not treat other users as Force On when audience fails.
        /// </summary>
        [Fact]
        public void ForceOffOnlyDoesNotPassOtherUsersWhoFailSegmentation()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutForceOffOnlySettings());
            var flag = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "country", "IN" } }));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Force-Off-only list: other users should still go through normal audience + traffic.
        /// </summary>
        [Fact]
        public void ForceOffOnlyStillAppliesSegmentationForOtherUsers()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutForceOffOnlySettings());
            var flag = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.NotNull(flag);
            Assert.True(flag.IsEnabled());
            Assert.Equal("forced_rollout", flag.GetVariable("string", ""));
        }

        /// <summary>
        /// Listed Force Off user stays excluded even when audience and traffic would pass.
        /// </summary>
        [Fact]
        public void ForceOffUserStaysExcludedWhenOnlyForceOffListExists()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutForceOffOnlySettings());
            var flag = vwo.GetFlag("feature1", User(ForcedUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.NotNull(flag);
            Assert.False(flag.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Run H — Root "not", both lists, and multiple Force Off lists
        // -------------------------------------------------------------------------

        /// <summary>
        /// Bare root "not" Force Off list should exclude the listed user.
        /// </summary>
        [Fact]
        public void RootNotForceOffOnlyExcludesListedUser()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["not"] = OrUsers(QaForcedHash)
            }));
            var flag = vwo.GetFlag("feature1", User(ForcedUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Bare root "not" Force Off: other users fall through to normal segmentation.
        /// </summary>
        [Fact]
        public void RootNotForceOffOnlySendsOtherUsersToSegmentation()
        {
            var settings = RolloutWithForceList(new JObject
            {
                ["not"] = OrUsers(QaForcedHash)
            });
            var vwo = InitializeVwoClientFromSettings(settings);

            var failing = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "country", "IN" } }));
            var passing = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.False(failing.IsEnabled());
            Assert.True(passing.IsEnabled());
        }

        /// <summary>
        /// User present on both Force Off and Force On lists must still be excluded.
        /// </summary>
        [Fact]
        public void UserOnBothListsIsExcluded()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForcedHash)
                }
            }));
            var flag = vwo.GetFlag("feature1", User(ForcedUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Force On user skips failing audience when Force Off + Force On lists both exist.
        /// </summary>
        [Fact]
        public void ForceOnUserSkipsFailingSegmentationWhenBothListsExist()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForced2Hash)
                }
            }));
            var flag = vwo.GetFlag("feature1", User(ForcedUser2, new Dictionary<string, object> { { "country", "IN" } }));

            Assert.True(flag.IsEnabled());
            Assert.Equal("forced_rollout", flag.GetVariable("string", ""));
        }

        /// <summary>
        /// User on neither list must not be forced when audience fails.
        /// </summary>
        [Fact]
        public void OtherUserFailingSegmentationIsNotForcedWhenBothListsExist()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForced2Hash)
                }
            }));
            var flag = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "country", "IN" } }));

            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Second nested Force Off list should still hard-exclude its user.
        /// </summary>
        [Fact]
        public void UserOnSecondForceOffListIsExcluded()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForced2Hash),
                    new JObject { ["not"] = OrUsers(QaForcedOffHash) }
                }
            }));
            var flag = vwo.GetFlag("feature1", User(ForcedOffUser, new Dictionary<string, object> { { "country", "US" } }));

            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Force On still works when two separate Force Off lists are present.
        /// </summary>
        [Fact]
        public void ForceOnUserStillForcedBesideTwoForceOffLists()
        {
            var vwo = InitializeVwoClientFromSettings(RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForced2Hash),
                    new JObject { ["not"] = OrUsers(QaForcedOffHash) }
                }
            }));
            var flag = vwo.GetFlag("feature1", User(ForcedUser2, new Dictionary<string, object> { { "country", "IN" } }));

            Assert.True(flag.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Run I — Personalize ignores a "not" list instead of inverting it
        // -------------------------------------------------------------------------

        /// <summary>
        /// Personalize with only a "not" list must not force other users on.
        /// </summary>
        [Fact]
        public void PersonalizeNotOnlyDoesNotForceOtherUsers()
        {
            var vwo = InitializeVwoClientFromSettings(PersonalizeWithForceList(new JObject
            {
                ["not"] = OrUsers(QaForcedHash)
            }));
            var flag = vwo.GetFlag("feature1", User(ControlUser));

            Assert.False(flag.IsEnabled());
        }

        /// <summary>
        /// Personalize with only a "not" list should still honor normal audience rules.
        /// </summary>
        [Fact]
        public void PersonalizeNotOnlyStillAppliesSegmentation()
        {
            var vwo = InitializeVwoClientFromSettings(PersonalizeWithForceList(new JObject
            {
                ["not"] = OrUsers(QaForcedHash)
            }));
            var flag = vwo.GetFlag("feature1", User(ControlUser, new Dictionary<string, object> { { "price", "999" } }));

            Assert.True(flag.IsEnabled());
        }

        /// <summary>
        /// Personalize Force On still works when a sibling "not" clause is present.
        /// </summary>
        [Fact]
        public void PersonalizeForceOnStillWorksBesideNot()
        {
            var vwo = InitializeVwoClientFromSettings(PersonalizeWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) },
                    OrUsers(QaForced2Hash)
                }
            }));
            var forced = vwo.GetFlag("feature1", User(ForcedUser2));
            var other = vwo.GetFlag("feature1", User(ControlUser));

            Assert.True(forced.IsEnabled());
            Assert.Equal("forced_personalize", forced.GetVariable("string", ""));
            Assert.False(other.IsEnabled());
        }

        // -------------------------------------------------------------------------
        // Helpers
        // -------------------------------------------------------------------------

        /// <summary>
        /// Builds an or-user force-list operand from one or more hashed user ids.
        /// </summary>
        private static JObject OrUsers(params string[] hashes)
        {
            return new JObject
            {
                ["or"] = new JArray
                {
                    new JObject { ["user"] = string.Join(",", hashes) }
                }
            };
        }

        /// <summary>
        /// Rollout at 100% traffic with a country=US audience and the given whitelistedSegments.
        /// </summary>
        private static JObject RolloutWithForceList(JObject whitelistedSegments)
        {
            // Clone the shared force-off fixture, then override traffic / audience / force list
            var settings = (JObject)SettingsLoader.LoadSettings("ROLLOUT_FORCE_OFF_HARD_EXCLUDE_SETTINGS.json").DeepClone();
            var campaign = (JObject)settings["campaigns"][0];
            campaign["percentTraffic"] = 100;

            var variation = (JObject)campaign["variations"][0];
            variation["segments"] = new JObject
            {
                ["or"] = new JArray
                {
                    new JObject
                    {
                        ["custom_variable"] = new JObject { ["country"] = "US" }
                    }
                }
            };
            variation["whitelistedSegments"] = whitelistedSegments;
            return settings;
        }

        /// <summary>
        /// Personalize-only feature (audience price=999) with the given whitelistedSegments.
        /// </summary>
        private static JObject PersonalizeWithForceList(JObject whitelistedSegments)
        {
            var settings = (JObject)SettingsLoader.LoadSettings("PERSONALIZE_FORCE_USERS_SETTINGS.json").DeepClone();
            settings["campaigns"][0]["variations"][0]["whitelistedSegments"] = whitelistedSegments;
            return settings;
        }

        /// <summary>
        /// Rollout whose whitelist contains only Forced OUT, plus a real audience segment.
        /// </summary>
        private static JObject RolloutForceOffOnlySettings()
        {
            return RolloutWithForceList(new JObject
            {
                ["and"] = new JArray
                {
                    new JObject { ["not"] = OrUsers(QaForcedHash) }
                }
            });
        }

        /// <summary>
        /// Builds a VWOContext for the given user id and optional custom variables.
        /// </summary>
        private static VWOContext User(string id, Dictionary<string, object> customVariables = null)
        {
            return new VWOContext
            {
                Id = id,
                CustomVariables = customVariables ?? new Dictionary<string, object>()
            };
        }

        /// <summary>
        /// Converts GetVariable numeric results to long for assertions.
        /// </summary>
        private static long AsLong(object value)
        {
            return System.Convert.ToInt64(value);
        }

        /// <summary>
        /// Boots a VWO client from a fixture file under Resources/.
        /// </summary>
        private static VWOClient InitializeVwoClient(string settingsFile)
        {
            return InitializeVwoClientFromSettings(SettingsLoader.LoadSettings(settingsFile));
        }

        /// <summary>
        /// Boots a VWO client from an in-memory settings JSON object.
        /// </summary>
        private static VWOClient InitializeVwoClientFromSettings(JObject settings)
        {
            string settingsJson = settings.ToString();

            var logger = new Dictionary<string, object> { { "level", "ERROR" } };
            var vwoBuilder = new VWOBuilder(new VWOInitOptions
            {
                SdkKey = SdkKey,
                AccountId = AccountId,
                Logger = logger
            });

            vwoBuilder.SetLogger();
            vwoBuilder.SetSettings(settingsJson);

            return VWO.Init(new VWOInitOptions
            {
                SdkKey = SdkKey,
                AccountId = AccountId,
                VwoBuilder = vwoBuilder
            });
        }
    }
}
