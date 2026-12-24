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

using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using WingifyFmeSdk;
using WingifyFmeSdk.Api;
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Models;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Logger.Core;
using WingifyFmeSdk.Packages.SegmentationEvaluator.Core;
using WingifyFmeSdk.Packages.SegmentationEvaluator.Evaluators;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Utils;
using Xunit;

namespace VWOFlagTesting.Tests
{
    public class CustomAttributeTests
    {
        public CustomAttributeTests()
        {
            new LoggerService(new Dictionary<string, object> { { "level", "ERROR" } });
            new SettingsManager(new WingifyInitOptions { AccountId = 123456, SdkKey = "test-sdk-key" });
        }
        private static Settings CreateBaseSettings()
        {
            return new Settings
            {
                AccountId = 123456,
                SdkKey = "test-sdk-key",
                Features = new List<Feature>(),
                Campaigns = new List<Campaign>(),
                Holdouts = new List<Holdout>()
            };
        }

        [Fact]
        public void SegmentEvaluator_EvaluatesCustomAttributeFromContext()
        {
            var context = new WingifyContext
            {
                Id = "user-1",
                CustomVariables = new Dictionary<string, object> { { "plan", "free" } },
                CustomAttributes = new Dictionary<string, object> { { "plan", "enterprise" } }
            };

            var evaluator = new SegmentEvaluator { context = context };
            var dsl = JToken.Parse("{\"custom_attribute\":{\"plan\":\"enterprise\"}}");

            Assert.True(evaluator.IsSegmentationValid(dsl, context.CustomVariables));

            var nonMatchingDsl = JToken.Parse("{\"custom_attribute\":{\"plan\":\"free\"}}");
            Assert.False(evaluator.IsSegmentationValid(nonMatchingDsl, context.CustomVariables));
        }

        [Fact]
        public void SegmentEvaluator_ReturnsFalseWhenCustomAttributesNullOrEmpty()
        {
            var context = new WingifyContext
            {
                Id = "user-2",
                CustomAttributes = null
            };

            var evaluator = new SegmentEvaluator { context = context };
            var dsl = JToken.Parse("{\"custom_attribute\":{\"tier\":\"gold\"}}");

            Assert.False(evaluator.IsSegmentationValid(dsl, new Dictionary<string, object>()));
        }

        [Fact]
        public void PostSegmentationUtil_AttachesCustomAttributesWithoutDuplicates()
        {
            var context = new WingifyContext
            {
                Id = "user-3",
                PostSegmentationVariables = new List<string> { "existing", "tier" },
                CustomAttributes = new Dictionary<string, object>
                {
                    { "tier", "gold" },
                    { "region_code", "APAC" }
                }
            };

            PostSegmentationUtil.AttachCustomAttributesForPostSegmentation(context);

            Assert.Equal(3, context.PostSegmentationVariables.Count);
            Assert.Contains("existing", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);
            Assert.Contains("region_code", context.PostSegmentationVariables);
        }

        [Fact]
        public async Task CampaignDecisionService_AttachesCustomAttributesOnlyWhenSegmentationPassesOrSkipped()
        {
            var settings = CreateBaseSettings();
            var feature = new Feature { Id = 1, Key = "feat1" };
            var decisionService = new CampaignDecisionService();

            // 1. No segments -> attaches custom attributes
            var ctxNoSeg = new WingifyContext
            {
                Id = "user-no-seg",
                CustomAttributes = new Dictionary<string, object> { { "tier", "pro" } }
            };
            var campaignNoSeg = new Campaign
            {
                Id = 1,
                Key = "camp1",
                Type = CampaignTypeEnum.AB.GetValue(),
                Segments = new Dictionary<string, object>()
            };
            await SegmentationManager.GetInstance().SetContextualData(settings, feature, ctxNoSeg);
            Assert.True(decisionService.GetPreSegmentationDecision(campaignNoSeg, ctxNoSeg));
            Assert.Contains("tier", ctxNoSeg.PostSegmentationVariables);

            // 2. Matching custom_attribute segment -> attaches custom attributes
            var ctxPass = new WingifyContext
            {
                Id = "user-pass",
                CustomAttributes = new Dictionary<string, object> { { "tier", "pro" } }
            };
            var campaignWithSeg = new Campaign
            {
                Id = 2,
                Key = "camp2",
                Type = CampaignTypeEnum.AB.GetValue(),
                Segments = new Dictionary<string, object>
                {
                    { "custom_attribute", new Dictionary<string, object> { { "tier", "pro" } } }
                }
            };
            await SegmentationManager.GetInstance().SetContextualData(settings, feature, ctxPass);
            Assert.True(decisionService.GetPreSegmentationDecision(campaignWithSeg, ctxPass));
            Assert.Contains("tier", ctxPass.PostSegmentationVariables);

            // 3. Failing custom_attribute segment -> does NOT attach custom attributes
            var ctxFail = new WingifyContext
            {
                Id = "user-fail",
                CustomAttributes = new Dictionary<string, object> { { "tier", "basic" } }
            };
            await SegmentationManager.GetInstance().SetContextualData(settings, feature, ctxFail);
            Assert.False(decisionService.GetPreSegmentationDecision(campaignWithSeg, ctxFail));
            Assert.DoesNotContain("tier", ctxFail.PostSegmentationVariables);
        }

        [Fact]
        public void NetworkUtil_PostSegmentationVariables_CustomVariableWinsOverCustomAttribute()
        {
            var settings = CreateBaseSettings();
            var context = new WingifyContext
            {
                Id = "user-post-seg",
                CustomVariables = new Dictionary<string, object>
                {
                    { "shared", "from_var" },
                    { "var_only", "v1" },
                    { "unregistered_var", "ignore" }
                },
                CustomAttributes = new Dictionary<string, object>
                {
                    { "shared", "from_attr" },
                    { "attr_only", "a1" },
                    { "unregistered_attr", "ignore" }
                },
                PostSegmentationVariables = new List<string> { "shared", "var_only", "attr_only", "missing" }
            };

            var payload = NetworkUtil.GetTrackUserPayloadData(settings, EventEnum.VARIATION_SHOWN.GetValue(), 10, 1, context);
            var d = (JObject)payload["d"];
            var visitor = (JObject)d["visitor"];
            var props = (JObject)visitor["props"];

            Assert.Equal("from_var", props["shared"]?.ToString());
            Assert.Equal("v1", props["var_only"]?.ToString());
            Assert.Equal("a1", props["attr_only"]?.ToString());
            Assert.Null(props["missing"]);
            Assert.Null(props["unregistered_var"]);
            Assert.Null(props["unregistered_attr"]);
        }

        [Fact]
        public async Task RuleEvaluationUtil_ForcedUserSendsCustomAttributesOnVariationShown()
        {
            var settings = CreateBaseSettings();
            var context = new WingifyContext
            {
                Id = "user-1",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "gold" },
                    { "tier", "enterprise" }
                }
            };
            var feature = new Feature { Id = 4, Key = "featureFlag4" };
            var campaign = BuildForcedRolloutCampaign(context);
            settings.Campaigns = new List<Campaign> { campaign };
            InitializeClient(settings);

            await SegmentationManager.GetInstance().SetContextualData(settings, feature, context);
            var result = RuleEvaluationUtil.EvaluateRule(
                settings,
                feature,
                campaign,
                context,
                new Dictionary<string, object>(),
                new Dictionary<int, string>(),
                new StorageService(),
                new Dictionary<string, object>());

            Assert.True((bool)result["preSegmentationResult"]);
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            var payload = NetworkUtil.GetTrackUserPayloadData(settings, EventEnum.VARIATION_SHOWN.GetValue(), campaign.Id, 1, context);
            var visitorProps = HoldoutVisitorProps(payload);
            Assert.Equal("gold", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        [Fact]
        public void GetFlag_ImpactOnSendsCustomAttributes()
        {
            var context = new WingifyContext
            {
                Id = "user-1",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "gold" },
                    { "tier", "enterprise" }
                }
            };
            var settings = BuildSettingsWithImpact(new Dictionary<string, object>
            {
                { "or", new List<object> { new Dictionary<string, object> { { "custom_attribute", new Dictionary<string, object> { { "plan", "gold" } } } } } }
            });
            InitializeClient(settings);
            SettingsUtil.ProcessSettings(settings);

            var flag = GetFlagAPI.GetFlag("featureFlag4", settings, context, new HooksManager(null));

            Assert.True(flag.IsEnabled());
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            var payload = NetworkUtil.GetTrackUserPayloadData(settings, EventEnum.VARIATION_SHOWN.GetValue(), 5, 2, context);
            var visitorProps = HoldoutVisitorProps(payload);
            Assert.Equal("gold", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        [Fact]
        public void GetFlag_ImpactOffStillSendsCustomAttributes()
        {
            var context = new WingifyContext
            {
                Id = "user-1",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "silver" },
                    { "tier", "enterprise" }
                }
            };
            var settings = BuildSettingsWithImpact(new Dictionary<string, object>
            {
                { "or", new List<object> { new Dictionary<string, object> { { "custom_attribute", new Dictionary<string, object> { { "plan", "gold" } } } } } }
            });
            InitializeClient(settings);
            SettingsUtil.ProcessSettings(settings);

            var flag = GetFlagAPI.GetFlag("featureFlag4", settings, context, new HooksManager(null));

            Assert.False(flag.IsEnabled());
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            var payload = NetworkUtil.GetTrackUserPayloadData(settings, EventEnum.VARIATION_SHOWN.GetValue(), 5, 1, context);
            var visitorProps = HoldoutVisitorProps(payload);
            Assert.Equal("silver", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        [Fact]
        public void SettingsUtil_GatewayServiceRequired_HandlesCustomAttributeInListAndBuiltInKeyNames()
        {
            // Case 1: custom_attribute with inlist(...) requires gateway service
            var settingsInList = new Settings
            {
                AccountId = 123456,
                SdkKey = "sdk-key",
                Campaigns = new List<Campaign>
                {
                    new Campaign
                    {
                        Id = 1,
                        Key = "c1",
                        Type = CampaignTypeEnum.AB.GetValue(),
                        Segments = new Dictionary<string, object>
                        {
                            { "custom_attribute", new Dictionary<string, object> { { "name", "inlist(123)" } } }
                        },
                        Variations = new List<Variation> { new Variation { Id = 1, Name = "v1" } }
                    }
                },
                Features = new List<Feature>
                {
                    new Feature
                    {
                        Id = 1,
                        Key = "f1",
                        Rules = new List<Rule> { new Rule { CampaignId = 1, RuleKey = "r1" } }
                    }
                }
            };

            SettingsUtil.ProcessSettings(settingsInList);
            Assert.True(settingsInList.Features[0].IsGatewayServiceRequired);

            // Case 2: custom_attribute named "city" does NOT require gateway service
            var settingsCityAttr = new Settings
            {
                AccountId = 123456,
                SdkKey = "sdk-key",
                Campaigns = new List<Campaign>
                {
                    new Campaign
                    {
                        Id = 2,
                        Key = "c2",
                        Type = CampaignTypeEnum.AB.GetValue(),
                        Segments = new Dictionary<string, object>
                        {
                            { "custom_attribute", new Dictionary<string, object> { { "city", "Delhi" } } }
                        },
                        Variations = new List<Variation> { new Variation { Id = 1, Name = "v1" } }
                    }
                },
                Features = new List<Feature>
                {
                    new Feature
                    {
                        Id = 2,
                        Key = "f2",
                        Rules = new List<Rule> { new Rule { CampaignId = 2, RuleKey = "r2" } }
                    }
                }
            };

            SettingsUtil.ProcessSettings(settingsCityAttr);
            Assert.False(settingsCityAttr.Features[0].IsGatewayServiceRequired);
        }

        [Fact]
        public async Task HoldoutUtil_AttachesCustomAttributesWhenHoldoutSegmentPasses()
        {
            var settings = CreateBaseSettings();
            settings.Holdouts = new List<Holdout>
            {
                new Holdout
                {
                    Id = 101,
                    Name = "holdout-1",
                    IsGlobal = true,
                    PercentTraffic = 100,
                    Segments = new Dictionary<string, object>
                    {
                        { "custom_attribute", new Dictionary<string, object> { { "plan", "gold" } } }
                    }
                }
            };
            var feature = new Feature { Id = 1, Key = "feat1" };
            var context = new WingifyContext
            {
                Id = "holdout-user",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "gold" },
                    { "tier", "enterprise" }
                }
            };

            await SegmentationManager.GetInstance().SetContextualData(settings, feature, context);
            var result = HoldoutUtil.GetMatchedHoldouts(settings, feature, context, null);

            // a passing holdout segment still registers the attributes for the in holdout impression
            Assert.Single(result.Item1);
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            // the holdout impression has to carry those values, otherwise reports cannot segment on them
            var visitorProps = HoldoutVisitorProps(result.Item3[0]);
            Assert.Equal("gold", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        [Fact]
        public async Task HoldoutUtil_AttachesCustomAttributesWhenHoldoutSegmentFails()
        {
            // silver user against a gold only holdout, so the holdout segment turns them away
            var settings = CreateBaseSettings();
            settings.Holdouts = new List<Holdout>
            {
                new Holdout
                {
                    Id = 101,
                    Name = "holdout-1",
                    IsGlobal = true,
                    PercentTraffic = 100,
                    Segments = new Dictionary<string, object>
                    {
                        { "custom_attribute", new Dictionary<string, object> { { "plan", "gold" } } }
                    }
                }
            };
            var feature = new Feature { Id = 1, Key = "feat1" };
            var context = new WingifyContext
            {
                Id = "holdout-user-fail",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "silver" },
                    { "tier", "enterprise" }
                }
            };

            await SegmentationManager.GetInstance().SetContextualData(settings, feature, context);
            var result = HoldoutUtil.GetMatchedHoldouts(settings, feature, context, null);

            // not in holdout is still reported, so the attributes have to be registered
            Assert.Empty(result.Item1);
            Assert.Single(result.Item2);
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            // the not in holdout impression carries the values reports will break the count down by
            var visitorProps = HoldoutVisitorProps(result.Item3[0]);
            Assert.Equal("silver", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        [Fact]
        public async Task HoldoutUtil_AttachesCustomAttributesWhenHoldoutTrafficAllocationFails()
        {
            var settings = CreateBaseSettings();
            settings.Holdouts = new List<Holdout>
            {
                new Holdout
                {
                    Id = 101,
                    Name = "holdout-1",
                    IsGlobal = true,
                    PercentTraffic = 0,
                    Segments = new Dictionary<string, object>
                    {
                        { "custom_attribute", new Dictionary<string, object> { { "plan", "gold" } } }
                    }
                }
            };
            var feature = new Feature { Id = 1, Key = "feat1" };
            var context = new WingifyContext
            {
                Id = "holdout-user-traffic",
                CustomAttributes = new Dictionary<string, object>
                {
                    { "plan", "gold" },
                    { "tier", "enterprise" }
                }
            };

            await SegmentationManager.GetInstance().SetContextualData(settings, feature, context);
            var result = HoldoutUtil.GetMatchedHoldouts(settings, feature, context, null);

            // traffic allocation still produces a not in holdout impression that reports count
            Assert.Empty(result.Item1);
            Assert.Single(result.Item2);
            Assert.Contains("plan", context.PostSegmentationVariables);
            Assert.Contains("tier", context.PostSegmentationVariables);

            var visitorProps = HoldoutVisitorProps(result.Item3[0]);
            Assert.Equal("gold", visitorProps["plan"]?.ToString());
            Assert.Equal("enterprise", visitorProps["tier"]?.ToString());
        }

        /// <summary>
        /// Returns the visitor properties from a holdout impression payload.
        /// </summary>
        private static JObject HoldoutVisitorProps(Dictionary<string, object> holdoutPayload)
        {
            var d = (JObject)holdoutPayload["d"];
            var visitor = (JObject)d["visitor"];
            return (JObject)visitor["props"];
        }

        private static Campaign BuildForcedRolloutCampaign(WingifyContext context)
        {
            string userHash = UUIDUtils.GetUUID(context.Id, "123456");
            return new Campaign
            {
                Id = 4,
                Key = "featureFlag4_rolloutRule1",
                Type = CampaignTypeEnum.ROLLOUT.GetValue(),
                PercentTraffic = 0,
                IsForcedVariationEnabled = true,
                Variations = new List<Variation>
                {
                    new Variation
                    {
                        Id = 1,
                        Name = "Rollout",
                        Weight = 100,
                        Segments = new Dictionary<string, object>
                        {
                            { "or", new List<object> { new Dictionary<string, object> { { "custom_variable", new Dictionary<string, object> { { "price", "999" } } } } } }
                        },
                        WhitelistedSegments = new Dictionary<string, object>
                        {
                            { "or", new List<object> { new Dictionary<string, object> { { "user", userHash } } } }
                        }
                    }
                }
            };
        }

        private static Settings BuildSettingsWithImpact(Dictionary<string, object> segments)
        {
            return new Settings
            {
                AccountId = 123456,
                SdkKey = "test-sdk-key",
                Campaigns = new List<Campaign>
                {
                    new Campaign
                    {
                        Id = 4,
                        Key = "featureFlag4_rolloutRule1",
                        Type = CampaignTypeEnum.ROLLOUT.GetValue(),
                        PercentTraffic = 100,
                        Variations = new List<Variation>
                        {
                            new Variation { Id = 1, Name = "Rollout", Weight = 100, Segments = segments }
                        }
                    }
                },
                Features = new List<Feature>
                {
                    new Feature
                    {
                        Id = 4,
                        Key = "featureFlag4",
                        Rules = new List<Rule> { new Rule { Type = CampaignTypeEnum.ROLLOUT.GetValue(), CampaignId = 4, VariationId = 1 } },
                        ImpactCampaign = new ImpactCampaign { CampaignId = 5 }
                    }
                },
                Holdouts = new List<Holdout>()
            };
        }

        private static void InitializeClient(Settings settings)
        {
            var builder = new WingifyBuilder(new WingifyInitOptions { SdkKey = "test-sdk-key", AccountId = 123456 });
            builder.SetSettings(JsonConvert.SerializeObject(settings));
            Wingify.Init(new WingifyInitOptions { SdkKey = "test-sdk-key", AccountId = 123456, VwoBuilder = builder });
        }
    }
}
