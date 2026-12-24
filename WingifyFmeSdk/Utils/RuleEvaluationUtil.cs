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
using WingifyFmeSdk.Enums;
using WingifyFmeSdk.Models;
using WingifyFmeSdk.Models.User;
using WingifyFmeSdk.Packages.Logger.Enums;
using WingifyFmeSdk.Services;
using WingifyFmeSdk.Packages.Logger.Core;
using static WingifyFmeSdk.Utils.DecisionUtil;
using static WingifyFmeSdk.Utils.ImpressionUtil;

namespace WingifyFmeSdk.Utils
{
    public static class RuleEvaluationUtil
    {
        /// <summary>
        /// This method checks if the user is whitelisted or not and if the user is part of the pre-segmentation.
        /// </summary>
        /// <param name="settings"></param>
        /// <param name="feature"></param>
        /// <param name="campaign"></param>
        /// <param name="context"></param>
        /// <param name="evaluatedFeatureMap"></param>
        /// <param name="megGroupWinnerCampaigns"></param>
        /// <param name="storageService"></param>
        /// <param name="decision"></param>
        /// <returns></returns>
        public static Dictionary<string, object> EvaluateRule(
            Settings settings,
            Feature feature,
            Campaign campaign,
            WingifyContext context,
            Dictionary<string, object> evaluatedFeatureMap,
            Dictionary<int, string> megGroupWinnerCampaigns,
            StorageService storageService,
            Dictionary<string, object> decision)
        {
            try
            {
                var checkResult = CheckWhitelistingAndPreSeg(
                    settings,
                    feature,
                    campaign,
                    context,
                    evaluatedFeatureMap,
                    megGroupWinnerCampaigns,
                    storageService,
                    decision
                );

                bool preSegmentationResult = (bool)checkResult["preSegmentationResult"];
                var whitelistedVariation = (Variation)checkResult["whitelistedObject"];

                if (preSegmentationResult && whitelistedVariation != null && whitelistedVariation.Id != null)
                {
                    decision["experimentId"] = campaign.Id;
                    decision["experimentKey"] = campaign.Key;
                    decision["experimentVariationId"] = whitelistedVariation.Id;

                    // force skips campaign pre-segmentation, so register attributes here before the impression is built
                    PostSegmentationUtil.AttachCustomAttributesForPostSegmentation(context);

                    ImpressionUtil.CreateAndSendImpressionForVariationShown(
                        settings,
                        campaign.Id,
                        whitelistedVariation.Id,
                        context,
                        feature.Key
                    );
                }

                return new Dictionary<string, object>
                {
                    { "preSegmentationResult", preSegmentationResult },
                    { "whitelistedObject", whitelistedVariation },
                    { "updatedDecision", decision }
                };
            }
            catch (Exception exception)
            {
                LogManager.GetInstance().ErrorLog("ERROR_EVALUATING_RULE", new Dictionary<string, string> { { "err", FunctionUtil.GetFormattedErrorMessage(exception) } }, new Dictionary<string, object> { { "an", ApiEnum.GET_FLAG.GetValue() } });

                // Safe defaults so GetFlag can keep going without KeyNotFoundException
                return new Dictionary<string, object>
                {
                    { "preSegmentationResult", false },
                    { "whitelistedObject", null },
                    { "updatedDecision", decision }
                };
            }
        }
    }
}
