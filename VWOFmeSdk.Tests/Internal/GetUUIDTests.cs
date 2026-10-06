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

using VWOFmeSdk;
using WingifyFmeSdk;
using WingifyFmeSdk.Utils;
using Xunit;

namespace VWOFlagTesting.Tests
{
    public class GetUUIDTests
    {
        [Fact]
        public void GetUUID_MatchesInternalGenerator_ForBothSdks()
        {
            const string userId = "user-123";
            const string accountId = "123456";

            string expected = UUIDUtils.GetUUID(userId, accountId);
            string wingifyUuid = Wingify.GetUUID(userId, accountId);
            string vwoUuid = VWO.GetUUID(userId, accountId);

            Assert.Equal(expected, wingifyUuid);
            Assert.Equal(expected, vwoUuid);
            Assert.Equal(wingifyUuid, vwoUuid);
            Assert.Equal("CC25A368ADA0542699EAD62489811105", wingifyUuid);
        }
    }
}
