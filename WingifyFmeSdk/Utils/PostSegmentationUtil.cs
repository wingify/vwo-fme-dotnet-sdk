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
using WingifyFmeSdk.Models.User;

namespace WingifyFmeSdk.Utils
{
    public static class PostSegmentationUtil
    {
        /// <summary>
        /// Registers every custom attribute key on the context so that the keys ride along on the
        /// variation shown event. Campaigns call this after the user qualifies. Holdouts call this
        /// for every impression, including not in holdout, and impact analysis calls this for both
        /// Flag On and Flag Off, so reports can break those counts down.
        /// </summary>
        /// <param name="context">The user context whose post-segmentation keys are updated in place.</param>
        public static void AttachCustomAttributesForPostSegmentation(WingifyContext context)
        {
            if (context == null || context.CustomAttributes == null || context.CustomAttributes.Count == 0)
            {
                return;
            }

            var postSegmentationVariables = context.PostSegmentationVariables;
            var updatedPostSegmentationVariables = postSegmentationVariables == null
                ? new List<string>()
                : new List<string>(postSegmentationVariables);

            foreach (var customAttribute in context.CustomAttributes)
            {
                if (!updatedPostSegmentationVariables.Contains(customAttribute.Key))
                {
                    updatedPostSegmentationVariables.Add(customAttribute.Key);
                }
            }

            context.PostSegmentationVariables = updatedPostSegmentationVariables;
        }
    }
}
