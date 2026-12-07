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
using Newtonsoft.Json.Linq;
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Models;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Packages.DecisionMaker;
using static WingifyFmeSdk.Utils.CampaignUtil;
using WingifyFmeSdk.Packages.SegmentationEvaluator.Core;
using WingifyFmeSdk.Packages.SegmentationEvaluator.Enums;
using WingifyFmeSdk.Decorators;
using WingifyFmeSdk.Utils;
using ConstantsNamespace = WingifyFmeSdk.Constants;

namespace WingifyFmeSdk.Utils
{
    public static class DecisionUtil
    {
        /// <summary>
        /// This method checks for whitelisting and pre-segmentation for a user in a campaign.
        /// </summary>
        /// <param name="settings">The settings object containing the account details.</param>
        /// <param name="feature">The feature associated with the campaign.</param>
        /// <param name="campaign">The campaign being evaluated.</param>
        /// <param name="context">The user context including user ID and custom variables.</param>
        /// <param name="evaluatedFeatureMap">A dictionary containing evaluated features for tracking.</param>
        /// <param name="megGroupWinnerCampaigns">A dictionary to track winning campaigns in mutually exclusive groups (MEG).</param>
        /// <param name="storageService">The storage service used for retrieving stored data.</param>
        /// <param name="decision">A dictionary to store decision-related variables.</param>
        /// <returns>A dictionary indicating whether pre-segmentation was successful and the whitelisted object if any.</returns>
        public static Dictionary<string, object> CheckWhitelistingAndPreSeg(
            Settings settings,
            Feature feature,
            Campaign campaign,
            WingifyContext context,
            Dictionary<string, object> evaluatedFeatureMap,
            Dictionary<int, string> megGroupWinnerCampaigns,
            StorageService storageService,
            Dictionary<string, object> decision)
        {
            // Generate a unique user ID for VWO
            string vwoUserId = UUIDUtils.GetUUID(context.Id, settings.AccountId.ToString());
            int campaignId = campaign.Id;

            // Force lists apply to Testing (AB), Rollout, and Personalize
            if (IsForceWhitelistingEligible(campaign))
            {
                // Put the right user id into targeting vars for force-list matching
                context.VariationTargetingVariables["_vwoUserId"] = GetForceMatchUserId(campaign, context.Id, vwoUserId);
                decision["variationTargetingVariables"] = context.VariationTargetingVariables;

                // Master switch from settings: skip force lists when this is off
                if (campaign.IsForcedVariationEnabled)
                {
                    // Rollout Force Off: hard-exclude this user from the rule
                    if (IsRolloutCampaign(campaign) && IsUserOnRolloutForceOffList(campaign, context))
                    {
                        LoggerService.Log(LogLevelEnum.INFO, "WHITELISTING_FORCED_OFF", new Dictionary<string, string>
                        {
                            { "userId", context.Id },
                            { "ruleType", ForceRuleTypeLabel(campaign) },
                            { "campaignKey", ForceCampaignKey(campaign) }
                        });

                        // Stop here — do not fall through to audience or traffic
                        return new Dictionary<string, object>
                        {
                            { "preSegmentationResult", false },
                            { "whitelistedObject", null }
                        };
                    }

                    // Not Force Off — see if this user is on the Force On list
                    var whitelistedVariation = CheckCampaignWhitelisting(campaign, context);
                    if (whitelistedVariation != null)
                    {
                        // Force On hit: return the variation and skip audience + traffic
                        return new Dictionary<string, object>
                        {
                            { "preSegmentationResult", true },
                            { "whitelistedObject", whitelistedVariation["variation"] }
                        };
                    }
                    // No force match — continue to normal MEG / pre-seg below
                }
                else
                {
                    // Force is disabled for this campaign, so skip the whitelist check
                    LoggerService.Log(LogLevelEnum.INFO, "WHITELISTING_SKIP", new Dictionary<string, string>
                    {
                        { "userId", context.Id },
                        { "ruleType", ForceRuleTypeLabel(campaign) },
                        { "campaignKey", ForceCampaignKey(campaign) },
                        { "variation", "" }
                    });
                }
            }

            // Set custom variables for pre-segmentation
            context.CustomVariables["_vwoUserId"] = campaign.IsUserListEnabled ? vwoUserId : context.Id;
            decision["customVariables"] = context.CustomVariables;

            var variationId = campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue()? (int?)campaign.Variations[0].Id : null;

            // Check if the campaign is part of a mutually exclusive group (MEG)
            var groupDetails = CampaignUtil.GetGroupDetailsIfCampaignPartOfIt(
                settings,
                campaignId,
                variationId);
            string groupId = groupDetails.ContainsKey("groupId") ? groupDetails["groupId"] : null;

            // Handle MEG (Mutually Exclusive Group) logic
            if (!string.IsNullOrEmpty(groupId))
            {
                int groupIdInt = int.Parse(groupId);
                if (megGroupWinnerCampaigns.TryGetValue(groupIdInt, out string groupWinnerCampaignId))
                {
                    if (campaign.Type == CampaignTypeEnum.AB.GetValue())
                    {
                        // Check if the campaign is the winner of the group
                        if (groupWinnerCampaignId == campaignId.ToString())
                        {
                            return new Dictionary<string, object>
                            {
                                {"preSegmentationResult", true},
                                {"whitelistedObject", null}
                            };
                        }
                    }
                    else if (campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
                    {
                        // Check if the campaign is the winner of the group
                        if (groupWinnerCampaignId == campaignId.ToString() + "_" + campaign.Variations[0].Id.ToString())
                        {
                            return new Dictionary<string, object>
                            {
                                {"preSegmentationResult", true},
                                {"whitelistedObject", null}
                            };
                        }
                    }
                    // As group is already evaluated, no need to check again, return false directly
                    return new Dictionary<string, object>
                    {
                        { "preSegmentationResult", false },
                        { "whitelistedObject", null }
                    };
                }
                else
                {
                    var storedData = new StorageDecorator().GetFeatureFromStorage(
                        $"{ConstantsNamespace.Constants.VWO_META_MEG_KEY}{groupId}",
                        context,
                        storageService
                    );
                    if (storedData != null && storedData.ContainsKey("experimentKey") && storedData.ContainsKey("experimentId"))
                    {
                        LoggerService.Log(LogLevelEnum.INFO, "MEG_CAMPAIGN_FOUND_IN_STORAGE", new Dictionary<string, string>
                        {
                            { "campaignKey", storedData["experimentKey"].ToString() },
                            { "userId", context.Id }
                        });

                        if (storedData["experimentId"].ToString() == campaignId.ToString())
                        {
                            // Return the campaign if the called campaignId matches
                            return new Dictionary<string, object>
                            {
                                { "preSegmentationResult", true },
                                { "whitelistedObject", null }
                            };
                        }
                        megGroupWinnerCampaigns[groupIdInt] = storedData["experimentId"].ToString();
                        return new Dictionary<string, object>
                        {
                            {"preSegmentationResult", false},
                            {"whitelistedObject", null}
                        };
                    }
                }
            }

            // If Whitelisting is skipped/failed and the campaign is not part of any MEG Groups
            bool isPreSegmentationPassed = new CampaignDecisionService().GetPreSegmentationDecision(campaign, context);

            if (isPreSegmentationPassed && !string.IsNullOrEmpty(groupId))
            {
                var winnerCampaign = MegUtil.EvaluateGroups(
                    settings,
                    feature,
                    int.Parse(groupId),
                    evaluatedFeatureMap,
                    context,
                    storageService
                );

                if (winnerCampaign != null && winnerCampaign.Id == campaignId)
                {
                    if (winnerCampaign.Type == CampaignTypeEnum.AB.GetValue())
                    {
                        return new Dictionary<string, object>
                        {
                            { "preSegmentationResult", true },
                            { "whitelistedObject", null }
                        };
                    }
                    else if (winnerCampaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue() && winnerCampaign.Variations[0].Id == campaign.Variations[0].Id)
                    {
                        return new Dictionary<string, object>
                        {
                            { "preSegmentationResult", true },
                            { "whitelistedObject", null }
                        };
                    }
                    else
                    {
                        // Update the MEG group winner campaigns map for Personalize
                        megGroupWinnerCampaigns[int.Parse(groupId)] = $"{winnerCampaign.Id}_{winnerCampaign.Variations[0].Id}";
                        return new Dictionary<string, object>
                        {
                            { "preSegmentationResult", false },
                            { "whitelistedObject", null }
                        };
                    }
                }
                else if (winnerCampaign != null)
                {
                    // Update the MEG group winner campaigns map
                    if (winnerCampaign.Type == CampaignTypeEnum.AB.GetValue())
                    {
                        megGroupWinnerCampaigns[int.Parse(groupId)] = winnerCampaign.Id.ToString();
                    }
                    else if (winnerCampaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
                    {
                        megGroupWinnerCampaigns[int.Parse(groupId)] = $"{winnerCampaign.Id}_{winnerCampaign.Variations[0].Id}";
                    }
                    return new Dictionary<string, object>
                    {
                        { "preSegmentationResult", false },
                        { "whitelistedObject", null }
                    };
                }

                // No winner found, mark group as evaluated with no winner
                megGroupWinnerCampaigns[int.Parse(groupId)] = "-1";
                return new Dictionary<string, object>
                {
                    { "preSegmentationResult", false },
                    { "whitelistedObject", null }
                };
            }

            return new Dictionary<string, object>
            {
                { "preSegmentationResult", isPreSegmentationPassed },
                { "whitelistedObject", null }
            };
        }

        /// <summary>
        /// This method evaluates the traffic for a user and returns the allotted variation.
        /// </summary>
        /// <param name="settings">The settings object containing the account details.</param>
        /// <param name="campaign">The campaign being evaluated.</param>
        /// <param name="context">The user context including user ID and custom variables.</param>
        /// <returns>The variation allotted to the user, or null if no variation is allotted.</returns>
        public static Variation EvaluateTrafficAndGetVariation(Settings settings, Campaign campaign, WingifyContext context)
        {
            var userId = context.Id;
            var bucketingId = CampaignUtil.GetBucketingIdForUser(context);
            // Get the variation allotted to the user
            var variation = new CampaignDecisionService().GetVariationAllotted(context, settings.AccountId.ToString(), campaign);
            if (variation == null)
            {
                // Log that the user did not get any variation
                LoggerService.Log(LogLevelEnum.INFO, "USER_CAMPAIGN_BUCKET_INFO", new Dictionary<string, string>
                {
                    { "userId", bucketingId != userId ? $"{userId} (Seed: {bucketingId})" : userId },
                    { "campaignKey", campaign.RuleKey },
                    { "status", "did not get any variation" }
                });
                return null;
            }

            // Log that the user got a specific variation
            LoggerService.Log(LogLevelEnum.INFO, "USER_CAMPAIGN_BUCKET_INFO", new Dictionary<string, string>
            {
                { "userId", bucketingId != userId ? $"{userId} (Seed: {bucketingId})" : userId },
                { "campaignKey", campaign.RuleKey },
                { "status", $"got variation: {variation.Name}" }
            });
            return variation;
        }

        /// <summary>
        /// This method checks if the user is whitelisted for the campaign.
        /// </summary>
        /// <param name="campaign">The campaign being evaluated.</param>
        /// <param name="context">The user context including user ID and custom variables.</param>
        /// <returns>A dictionary containing the whitelisted variation and its details if the user is whitelisted, otherwise null.</returns>
        private static Dictionary<string, object> CheckCampaignWhitelisting(Campaign campaign, WingifyContext context)
        {
            var whitelistingResult = EvaluateWhitelisting(campaign, context);
            var status = whitelistingResult != null ? StatusEnum.PASSED : StatusEnum.FAILED;
            var variationString = whitelistingResult?["variationName"]?.ToString() ?? string.Empty;

            // Log the result of whitelisting
            LoggerService.Log(LogLevelEnum.INFO, "WHITELISTING_STATUS", new Dictionary<string, string>
            {
                { "userId", context.Id },
                { "ruleType", ForceRuleTypeLabel(campaign) },
                { "campaignKey", ForceCampaignKey(campaign) },
                { "status", status.GetStatus() },
                { "variationString", variationString }
            });

            return whitelistingResult;
        }

        /// <summary>
        /// This method evaluates the whitelisting criteria for a user in a campaign.
        /// </summary>
        /// <param name="campaign">The campaign being evaluated.</param>
        /// <param name="context">The user context including user ID and custom variables.</param>
        /// <returns>A dictionary containing the whitelisted variation and its details if the user meets the whitelisting criteria, otherwise null.</returns>
        private static Dictionary<string, object> EvaluateWhitelisting(Campaign campaign, WingifyContext context)
        {
            // Rollout / Personalize: force list lives on variations[0].whitelistedSegments
            if (campaign.Type == CampaignTypeEnum.ROLLOUT.GetValue()
                || campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
            {
                return EvaluateVariationWhitelistedSegments(campaign, context);
            }

            var targetedVariations = new List<Variation>();

            // Loop through each variation in the campaign
            foreach (var variation in campaign.Variations)
            {
                // Skip if the variation has no segments defined
                if (variation.Segments != null && variation.Segments.Count == 0)
                {
                    LoggerService.Log(LogLevelEnum.INFO, "WHITELISTING_SKIP", new Dictionary<string, string>
                    {
                        { "userId", context.Id },
                        { "ruleType", ForceRuleTypeLabel(campaign) },
                        { "campaignKey", ForceCampaignKey(campaign) },
                        { "variation", !string.IsNullOrEmpty(variation.Name) ? $"for variation: {variation.Name}" : "" }
                    });
                    continue;
                }

                // Evaluate segmentation for each variation
                if (variation.Segments != null)
                {
                    var segmentationResult = SegmentationManager.GetInstance().ValidateSegmentation(
                        variation.Segments,
                        (Dictionary<string, object>)context.VariationTargetingVariables);
                    if (segmentationResult)
                    {
                        targetedVariations.Add(FunctionUtil.CloneObject(variation));
                    }
                }
            }

            Variation whitelistedVariation = null;

            // If multiple variations are targeted, scale the weights and get the variation
            if (targetedVariations.Count > 1)
            {
                // Resolve bucketing ID for whitelisting
                var bucketingId = CampaignUtil.GetBucketingIdForUser(context);
                CampaignUtil.ScaleVariationWeights(targetedVariations);
                int currentAllocation = 0;
                foreach (var variation in targetedVariations)
                {
                    int stepFactor = CampaignUtil.AssignRangeValues(variation, currentAllocation);
                    currentAllocation += stepFactor;
                }

                whitelistedVariation = new CampaignDecisionService().GetVariation(targetedVariations, new DecisionMaker().CalculateBucketValue(CampaignUtil.GetBucketingSeed(bucketingId, campaign, null)));
            }
            else if (targetedVariations.Count == 1)
            {
                whitelistedVariation = targetedVariations[0];
            }

            if (whitelistedVariation != null)
            {
                return WhitelistingResultMap(whitelistedVariation);
            }

            return null;
        }

        /// <summary>
        /// Force On for Rollout / Personalize using <see cref="Variation.WhitelistedSegments"/>.
        /// Rollout may also include Force Off (<c>not</c>); that is handled upstream as hard-exclude.
        /// A list that contains only Force Off must not count as a whitelist pass.
        /// Personalize supports Force On only; any <c>not</c> there is ignored rather than inverted.
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <param name="context">User context (must already have <c>_vwoUserId</c> set).</param>
        /// <returns>Whitelisted variation map, or null if the user is not forced on.</returns>
        private static Dictionary<string, object> EvaluateVariationWhitelistedSegments(Campaign campaign, WingifyContext context)
        {   
            // Check if the campaign has any variations, if not return null
            if (campaign.Variations == null || campaign.Variations.Count == 0)
            {
                return null;
            }
            // Force On list lives on the first (only) variation
            Variation variation = campaign.Variations[0];
            Dictionary<string, object> whitelistSegments = variation.WhitelistedSegments;
            // Check if the variation has any whitelisted segments
            if (whitelistSegments == null || whitelistSegments.Count == 0)
            {
                // If the variation has no whitelisted segments, log that we are skipping the variation and return null
                LoggerService.Log(LogLevelEnum.INFO, "WHITELISTING_SKIP", new Dictionary<string, string>
                {
                    { "userId", context.Id },
                    { "ruleType", ForceRuleTypeLabel(campaign) },
                    { "campaignKey", ForceCampaignKey(campaign) },
                    { "variation", "" }
                });
                return null;
            }

            // Forced OUT is a "not" list (Rollout applies it earlier as a hard exclude).
            // Evaluating that "not" here would pass every user who is not on the list and skip pre-segmentation.
            // Keep only the Forced IN clauses for this check.
            JToken forceOnSegments = ForceOnSegmentsOnly(JToken.FromObject(whitelistSegments));
            if (!(forceOnSegments is JObject forceOnSegmentObject) || !forceOnSegmentObject.HasValues)
            {
                return null;
            }

            // Match hashed _vwoUserId against whitelistedSegments (Force On - For rollout and personalize)
            bool isForceOnMatch = SegmentationManager.GetInstance().ValidateSegmentation(
                forceOnSegments,
                (Dictionary<string, object>)context.VariationTargetingVariables);

            // Force On miss -> fall through to normal audience + traffic
            if (!isForceOnMatch)
            {
                return null;
            }

            // If the user is whitelisted, return the whitelisted variation
            return WhitelistingResultMap(FunctionUtil.CloneObject(variation));
        }

        /// <summary>
        /// Drop Forced OUT (<c>not</c>) nodes so a force-off-only list is not treated as Force On.
        /// Returns null when nothing but Forced OUT remains.
        /// </summary>
        /// <param name="segmentNode">Current DSL node.</param>
        /// <returns>DSL with <c>not</c> nodes removed, or null when empty.</returns>
        private static JToken ForceOnSegmentsOnly(JToken segmentNode)
        {
            // Arrays: strip "not" from each child and keep what remains
            if (segmentNode is JArray segmentArray)
            {
                var retainedForceOnSegments = new JArray();
                foreach (JToken childSegmentNode in segmentArray)
                {
                    JToken forceOnChildSegments = ForceOnSegmentsOnly(childSegmentNode);
                    if (forceOnChildSegments != null)
                    {
                        retainedForceOnSegments.Add(forceOnChildSegments);
                    }
                }

                // Empty array means there was nothing left for Force On
                return retainedForceOnSegments.Count > 0 ? retainedForceOnSegments : null;
            }

            // Leaf values (strings, numbers, etc.) are kept as-is
            if (!(segmentNode is JObject segmentObject))
            {
                return segmentNode;
            }

            // Objects: drop "not" keys and recurse into the rest
            var forceOnSegmentObject = new JObject();
            foreach (JProperty segmentProperty in segmentObject.Properties())
            {
                if (segmentProperty.Name == SegmentOperatorValueEnum.NOT.GetValue())
                {
                    continue;
                }

                JToken forceOnChildSegments = ForceOnSegmentsOnly(segmentProperty.Value);
                if (forceOnChildSegments != null)
                {
                    forceOnSegmentObject[segmentProperty.Name] = forceOnChildSegments;
                }
            }

            // Nothing left after removing Forced OUT lists
            return forceOnSegmentObject.Count > 0 ? forceOnSegmentObject : null;
        }

        /// <summary>
        /// Build the standard whitelisting result map from a variation.
        /// </summary>
        /// <param name="whitelistedVariation">Variation to wrap, or null.</param>
        /// <returns>Map with variation / variationName / variationId, or null.</returns>
        private static Dictionary<string, object> WhitelistingResultMap(Variation whitelistedVariation)
        {
            if (whitelistedVariation == null)
            {
                return null;
            }

            return new Dictionary<string, object>
            {
                { "variation", whitelistedVariation },
                { "variationName", whitelistedVariation.Name },
                { "variationId", whitelistedVariation.Id }
            };
        }

        /// <summary>
        /// Whether this campaign type supports force/whitelisting evaluation.
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <returns>True for AB, Rollout, or Personalize.</returns>
        private static bool IsForceWhitelistingEligible(Campaign campaign)
        {
            return campaign.Type == CampaignTypeEnum.AB.GetValue()
                || campaign.Type == CampaignTypeEnum.ROLLOUT.GetValue()
                || campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue();
        }

        /// <summary>
        /// User id compared against force lists in variation targeting variables.
        /// Rollout / Personalize always use the hashed UUID; Testing uses the hashed id only when <see cref="Campaign.IsUserListEnabled"/>.
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <param name="userId">Raw user id from context.</param>
        /// <param name="vwoUserId">Precomputed <see cref="UUIDUtils.GetUUID"/> hash.</param>
        /// <returns>Id to put into <c>_vwoUserId</c>.</returns>
        private static string GetForceMatchUserId(Campaign campaign, string userId, string vwoUserId)
        {
            // Rollout / Personalize force lists always store hashed UUIDs
            if (campaign.Type == CampaignTypeEnum.ROLLOUT.GetValue()
                || campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
            {
                return vwoUserId;
            }

            // Testing (AB): use hash only when the user-list flag is on
            return campaign.IsUserListEnabled ? vwoUserId : userId;
        }

        /// <summary>
        /// Whether this campaign is a Rollout rule.
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <returns>True for FLAG_ROLLOUT.</returns>
        private static bool IsRolloutCampaign(Campaign campaign)
        {
            return campaign.Type == CampaignTypeEnum.ROLLOUT.GetValue();
        }

        /// <summary>
        /// Rollout-only: true when the user is on the Forced OUT list in <c>whitelistedSegments</c>.
        /// Personalize has Forced IN only (no <c>not</c> / Forced OUT list).
        /// </summary>
        /// <param name="campaign">Rollout campaign.</param>
        /// <param name="context">User context (must already have <c>_vwoUserId</c> set).</param>
        /// <returns>True if this user must be hard-excluded from the rollout rule.</returns>
        private static bool IsUserOnRolloutForceOffList(Campaign campaign, WingifyContext context)
        {
            // Check if the campaign is a rollout campaign, if not return false
            if (!IsRolloutCampaign(campaign))
            {
                return false;
            }

            // Check if the campaign has any variations, if not return false
            if (campaign.Variations == null || campaign.Variations.Count == 0)
            {
                return false;
            }

            // Check if the variation has any whitelisted segments, if not return false
            Dictionary<string, object> rolloutForceSegments = campaign.Variations[0].WhitelistedSegments;
            if (rolloutForceSegments == null || rolloutForceSegments.Count == 0)
            {
                return false;
            }

            // Pull out every "not" block — that is the Forced OUT user list
            var rolloutForceOffOperands = new List<JToken>();
            CollectRolloutForceOffNotOperands(JToken.FromObject(rolloutForceSegments), rolloutForceOffOperands);
            if (rolloutForceOffOperands.Count == 0)
            {
                return false;
            }

            // Match current user against each Forced OUT list
            var targetingVariables = (Dictionary<string, object>)context.VariationTargetingVariables;
            foreach (JToken rolloutForceOffOperand in rolloutForceOffOperands)
            {
                // Skip non-object operands (same as Node isObject guard)
                if (!(rolloutForceOffOperand is JObject))
                {
                    continue;
                }

                if (SegmentationManager.GetInstance().ValidateSegmentation(rolloutForceOffOperand, targetingVariables))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Collects every value under a <c>not</c> key in Rollout force-list DSL (Forced OUT lists only).
        /// </summary>
        /// <param name="segmentNode">Current DSL node.</param>
        /// <param name="forceOffOperands">Accumulator for <c>not</c> operand values.</param>
        private static void CollectRolloutForceOffNotOperands(JToken segmentNode, List<JToken> forceOffOperands)
        {
            // Walk object keys and pick up any "not" Forced OUT blocks
            if (segmentNode is JObject segmentObject)
            {
                foreach (JProperty segmentProperty in segmentObject.Properties())
                {
                    // Found a Forced OUT list — keep its inner operand
                    if (segmentProperty.Name == SegmentOperatorValueEnum.NOT.GetValue())
                    {
                        forceOffOperands.Add(segmentProperty.Value);
                    }

                    // Keep searching nested objects/arrays for more "not" blocks
                    CollectRolloutForceOffNotOperands(segmentProperty.Value, forceOffOperands);
                }
            }
            else if (segmentNode is JArray segmentArray)
            {
                // Each array item may itself contain a "not"
                foreach (JToken childSegmentNode in segmentArray)
                {
                    CollectRolloutForceOffNotOperands(childSegmentNode, forceOffOperands);
                }
            }
        }

        /// <summary>
        /// Log label for force/whitelist messages (parity with Testing "experiment").
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <returns>Rule type label used in WHITELISTING_* messages.</returns>
        private static string ForceRuleTypeLabel(Campaign campaign)
        {
            // Used in WHITELISTING_* log messages as the rule type prefix
            if (campaign.Type == CampaignTypeEnum.ROLLOUT.GetValue())
            {
                return "rollout";
            }

            if (campaign.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
            {
                return "personalize";
            }

            // Testing (AB) keeps the older "experiment" label
            return "experiment";
        }

        /// <summary>
        /// Campaign key used in force/whitelist log messages.
        /// </summary>
        /// <param name="campaign">Campaign being evaluated.</param>
        /// <returns>Campaign key string for logs.</returns>
        private static string ForceCampaignKey(Campaign campaign)
        {
            // Testing (AB) logs the campaign key as-is
            if (campaign.Type == CampaignTypeEnum.AB.GetValue())
            {
                return campaign.Key;
            }

            string campaignName = campaign.Name ?? string.Empty;
            string ruleKey = campaign.RuleKey ?? string.Empty;

            // Rollout / Personalize: prefer "name_ruleKey" when both exist
            if (!string.IsNullOrEmpty(campaignName) && !string.IsNullOrEmpty(ruleKey))
            {
                return $"{campaignName}_{ruleKey}";
            }

            // Fall back to campaign key if name/ruleKey are incomplete
            if (!string.IsNullOrEmpty(campaign.Key))
            {
                return campaign.Key;
            }

            // Last resort: whichever of ruleKey or name is available
            return !string.IsNullOrEmpty(ruleKey) ? ruleKey : campaignName;
        }
    }
}
