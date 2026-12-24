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
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json; // Ensure the correct namespace for JsonSerializer is included
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Models;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Services;
using static WingifyFmeSdk.Utils.CampaignUtil;
using WingifyFmeSdk.Packages.Logger.Core;

namespace WingifyFmeSdk.Utils
{
    public static class SettingsUtil
    {
        /// <summary>
        /// This method processes the settings and sets the variation allocation for each campaign.
        /// </summary>
        /// <param name="settings"></param>
        public static void ProcessSettings(Settings settings)
        {
            try
            {
                var campaigns = settings.Campaigns;
                
                // In case of Panic Mode on, the settings come with empty features and campaigns list.
                // The below check handles it and prevents NullReferenceException.
                if (campaigns != null)
                {
                    for (int i = 0; i < campaigns.Count; i++)
                    {
                        var campaign = campaigns[i];
                        SetVariationAllocation(campaign);
                        campaigns[i] = campaign;
                    }
                }
                AddLinkedCampaignsToSettings(settings);
                AddIsGatewayServiceRequiredFlag(settings);
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("ERROR_PROCESSING_SETTINGS", new Dictionary<string, string> { { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.INIT.GetValue() } });   
            }
        }

        /// <summary>
        /// This method adds linked campaigns to the settings.
        /// </summary>
        /// <param name="settings"></param>
        private static void AddLinkedCampaignsToSettings(Settings settings)
        {
            if (settings.Features == null) return;
            var campaigns = settings.Campaigns ?? new List<Campaign>();
            var campaignMap = campaigns.ToDictionary(campaign => campaign.Id, campaign => campaign);

            foreach (var feature in settings.Features)
            {
                if (feature.Rules == null) continue;

                var rulesLinkedCampaignModel = feature.Rules.Select(rule =>
                {
                    if (!campaignMap.TryGetValue(rule.CampaignId, out var originalCampaign))
                        return null;

                    originalCampaign.RuleKey = rule.RuleKey;
                    // Create a new campaign instance and initialize it
                    var campaign = new Campaign();
                    campaign.SetModelFromDictionary(originalCampaign);

                    // Preserve the original variations
                    var originalVariations = new List<Variation>(originalCampaign.Variations);
                    if (rule.VariationId != null && rule.VariationId != 0)
                    {
                        // Filter variations based on the rule's VariationId
                        var filteredVariations = originalVariations.Where(v => v.Id == rule.VariationId).ToList();

                        // Only update variations if a match is found
                        if (filteredVariations.Any())
                        {
                            campaign.Variations = filteredVariations;
                        }
                    }
                    return campaign;
                }).Where(campaign => campaign != null).ToList();

                feature.RulesLinkedCampaign = rulesLinkedCampaignModel;
            }
        }

        /// <summary>
        /// This method adds the IsGatewayServiceRequired flag to the settings.
        /// </summary>
        /// <param name="settings"></param>
        private static void AddIsGatewayServiceRequiredFlag(Settings settings)
        {
            var pattern = new Regex(@"\b(country|region|city|os|device_type|browser_string|ua|browser_version|os_version)\b|""(?:custom_variable|custom_attribute)""\s*:\s*{\s*""name""\s*:\s*""inlist\([^)]*\)""");

            if (settings.Features != null)
            {
                foreach (var feature in settings.Features)
                {
                    if (feature.RulesLinkedCampaign == null)
                        continue;

                    foreach (var rule in feature.RulesLinkedCampaign)
                    {
                        if (rule.Variations == null || rule.Variations.Count == 0)
                        {
                            continue;
                        }

                    var segments = (rule.Type == CampaignTypeEnum.ROLLOUT.GetValue() || rule.Type == CampaignTypeEnum.PERSONALIZE.GetValue())
                        ? rule.Variations[0].Segments
                        : rule.Segments;

                    if (segments == null)
                        continue;

                    var jsonSegments = JsonConvert.SerializeObject(segments);
                    
                    if (CheckGatewayServiceRequired(jsonSegments, pattern))
                    {
                        feature.IsGatewayServiceRequired = true;
                        break;
                    }
                }
            }
            } // Close if (settings.Features != null)

            if (settings.Holdouts != null)
            {
                foreach (var holdout in settings.Holdouts)
                {
                    var segments = holdout.Segments;

                    if (segments == null)
                        continue;

                    var jsonSegments = JsonConvert.SerializeObject(segments);
                    
                    if (CheckGatewayServiceRequired(jsonSegments, pattern))
                    {
                        holdout.IsGatewayServiceRequired = true;
                    }
                }
            }
        }

        private static bool CheckGatewayServiceRequired(string jsonSegments, Regex pattern)
        {
            var matches = pattern.Matches(jsonSegments);
            foreach (Match match in matches)
            {
                if (Regex.IsMatch(match.Value, @"\b(country|region|city|os|device_type|browser_string|ua|os_version|browser_version)\b"))
                {
                    if (!IsWithinCustomOperandBlock(match.Index, jsonSegments))
                    {
                        return true;
                    }
                }
                else
                {
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// This method checks if the index is within a custom_variable or custom_attribute block.
        /// </summary>
        /// <param name="startIndex"></param>
        /// <param name="input"></param>
        /// <returns></returns>
        private static bool IsWithinCustomOperandBlock(int startIndex, string input)
        {
            var customVariableIndex = input.LastIndexOf("\"custom_variable\"", startIndex, StringComparison.Ordinal);
            var customAttributeIndex = input.LastIndexOf("\"custom_attribute\"", startIndex, StringComparison.Ordinal);
            var index = Math.Max(customVariableIndex, customAttributeIndex);
            if (index == -1) return false;

            var closingBracketIndex = input.IndexOf("}", index, StringComparison.Ordinal);
            return closingBracketIndex != -1 && startIndex < closingBracketIndex;
        }
    }
}